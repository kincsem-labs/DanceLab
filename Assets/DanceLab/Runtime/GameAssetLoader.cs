using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>
    /// Streams an encrypted game asset bundle and xor decodes it on the fly, using the
    /// per file key held in the game meta database. The bytes past the header are
    /// scrambled with a repeating eleven byte key derived from that database value.
    /// </summary>
    public class GameDecryptStream : FileStream
    {
        private readonly byte[] scrambleKey;

        public GameDecryptStream(string path, long key) : base(path, FileMode.Open, FileAccess.Read, FileShare.Read)
        {
            if (key == 0)
            {
                scrambleKey = null;
                return;
            }

            byte[] baseKey =
            {
                0x53, 0x2B, 0x46, 0x31, 0xE4, 0xA7, 0xB9, 0x47, 0x3E, 0x7C, 0xFB
            };
            var keyBytes = BitConverter.GetBytes(key);
            scrambleKey = new byte[88];
            for (var i = 0; i < 11; i++)
            {
                for (var j = 0; j < 8; j++)
                {
                    scrambleKey[i * 8 + j] = (byte)(baseKey[i] ^ keyBytes[j]);
                }
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            if (scrambleKey != null)
            {
                for (var i = 0; i < read; i++)
                {
                    var position = Position - read + i;
                    if (position >= 256)
                    {
                        buffer[offset + i] ^= scrambleKey[(int)(position % 88)];
                    }
                }
            }
            return read;
        }
    }

    /// <summary>
    /// Reads the encrypted game meta database to turn an asset name into the bundle
    /// that holds it and the key that scrambles that bundle.
    /// </summary>
    public static class GameMetaReader
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private const string NativeLib = "sqlite3mc_x64";
#elif UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
        private const string NativeLib = "sqlite3mc_mac";
#else
        private const string NativeLib = "sqlite3mc";
#endif

        private const int SqliteOk = 0;
        private const int SqliteRow = 100;
        private const int SqliteOpenReadOnly = 0x00000001;

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_open_v2")]
        private static extern int SqliteOpen(byte[] filename, out IntPtr db, int flags, IntPtr vfs);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_key")]
        private static extern int SqliteKey(IntPtr db, byte[] key, int keyLen);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_prepare_v2")]
        private static extern int SqlitePrepare(IntPtr db, byte[] sql, int sqlLen, out IntPtr statement, IntPtr tail);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_step")]
        private static extern int SqliteStep(IntPtr statement);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_text")]
        private static extern IntPtr SqliteColumnText(IntPtr statement, int column);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_int64")]
        private static extern long SqliteColumnInt64(IntPtr statement, int column);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_finalize")]
        private static extern int SqliteFinalize(IntPtr statement);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_close")]
        private static extern int SqliteClose(IntPtr db);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_errmsg")]
        private static extern IntPtr SqliteErrMsg(IntPtr db);

        /// <summary>One row of the meta database: where an asset lives and how it is keyed.</summary>
        public sealed class AssetRow
        {
            public string name;
            public string hash;
            public long length;
            public long key;

            /// <summary>Bundles that must be loaded before this one so its externals resolve.</summary>
            public string prereq;
        }

        /// <summary>An open handle to the meta database.</summary>
        public sealed class MetaDb : IDisposable
        {
            private IntPtr handle;

            public static MetaDb Open(string metaPath)
            {
                if (!File.Exists(metaPath))
                {
                    Debug.LogWarning($"[dancelab] meta database not found: {metaPath}");
                    return null;
                }

                var rc = SqliteOpen(Utf8Z(metaPath), out var db, SqliteOpenReadOnly, IntPtr.Zero);
                if (rc != SqliteOk)
                {
                    Debug.LogWarning($"[dancelab] meta database open failed ({rc}): {metaPath}");
                    return null;
                }

                var key = MetaKey();
                SqliteKey(db, key, key.Length);
                return new MetaDb { handle = db };
            }

            /// <summary>Finds the row for one asset name, or null when it is absent.</summary>
            public AssetRow Lookup(string assetName)
            {
                if (handle == IntPtr.Zero)
                {
                    return null;
                }

                var sql = Utf8Z($"SELECT n, h, l, e, d FROM a WHERE n = '{assetName}'");
                var rc = SqlitePrepare(handle, sql, sql.Length, out var statement, IntPtr.Zero);
                if (rc != SqliteOk)
                {
                    Debug.LogWarning($"[dancelab] meta query failed for {assetName}");
                    return null;
                }

                AssetRow row = null;
                if (SqliteStep(statement) == SqliteRow)
                {
                    row = new AssetRow
                    {
                        name = MarshalString(SqliteColumnText(statement, 0)),
                        hash = MarshalString(SqliteColumnText(statement, 1)),
                        length = SqliteColumnInt64(statement, 2),
                        key = SqliteColumnInt64(statement, 3),
                        prereq = MarshalString(SqliteColumnText(statement, 4))
                    };
                }
                SqliteFinalize(statement);
                return row;
            }

            /// <summary>
            /// Lists asset names under one folder prefix, most specific last, so the
            /// caller can pick the take it wants from what the install actually has.
            /// </summary>
            public List<string> NamesUnder(string prefix, int limit)
            {
                var names = new List<string>();
                if (handle == IntPtr.Zero)
                {
                    return names;
                }

                var sql = Utf8Z($"SELECT n FROM a WHERE n LIKE '{prefix}%' ORDER BY n DESC LIMIT {limit}");
                var rc = SqlitePrepare(handle, sql, sql.Length, out var statement, IntPtr.Zero);
                if (rc != SqliteOk)
                {
                    Debug.LogWarning($"[dancelab] meta name query failed for {prefix}");
                    return names;
                }

                while (SqliteStep(statement) == SqliteRow)
                {
                    names.Add(MarshalString(SqliteColumnText(statement, 0)));
                }
                SqliteFinalize(statement);
                return names;
            }

            /// <summary>Lists asset names matching a substring, for finding outfit variants.</summary>
            public List<string> NamesContaining(string fragment, int limit)
            {
                var names = new List<string>();
                if (handle == IntPtr.Zero)
                {
                    return names;
                }

                var sql = Utf8Z($"SELECT n FROM a WHERE n LIKE '%{fragment}%' ORDER BY n LIMIT {limit}");
                var rc = SqlitePrepare(handle, sql, sql.Length, out var statement, IntPtr.Zero);
                if (rc != SqliteOk)
                {
                    Debug.LogWarning($"[dancelab] meta name query failed for {fragment}");
                    return names;
                }

                while (SqliteStep(statement) == SqliteRow)
                {
                    names.Add(MarshalString(SqliteColumnText(statement, 0)));
                }
                SqliteFinalize(statement);
                return names;
            }

            public void Dispose()
            {
                if (handle != IntPtr.Zero)
                {
                    SqliteClose(handle);
                    handle = IntPtr.Zero;
                }
            }
        }

        private static readonly Dictionary<string, AssetBundle> openBundles = new Dictionary<string, AssetBundle>();

        /// <summary>
        /// Opens the bundle for one meta row, reusing an already-open instance so Unity
        /// never hits "another AssetBundle with the same files is already loaded".
        /// </summary>
        public static AssetBundle OpenBundle(AssetRow row, string dataRoot)
        {
            if (row == null || string.IsNullOrEmpty(row.hash))
            {
                return null;
            }

            lock (openBundles)
            {
                if (openBundles.TryGetValue(row.hash, out var cached) && cached != null)
                {
                    return cached;
                }
            }

            var path = Path.Combine(dataRoot, "dat", row.hash.Substring(0, 2), row.hash);
            if (!File.Exists(path))
            {
                Debug.LogWarning($"[dancelab] bundle file missing on disk: {path}");
                return null;
            }

            try
            {
                var bundle = AssetBundle.LoadFromStream(new GameDecryptStream(path, row.key));
                if (bundle == null)
                {
                    Debug.LogWarning($"[dancelab] bundle would not load: {row.name}");
                    return null;
                }
                lock (openBundles)
                {
                    openBundles[row.hash] = bundle;
                }
                return bundle;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[dancelab] bundle open failed for {row.name}: {e.Message}");
                return null;
            }
        }

        private static byte[] MetaKey()
        {
            byte[] dbKey =
            {
                0x6D, 0x5B, 0x65, 0x33, 0x63, 0x36, 0x63, 0x25, 0x54, 0x71, 0x2D, 0x73,
                0x50, 0x53, 0x63, 0x38, 0x6D, 0x34, 0x37, 0x7B, 0x35, 0x63, 0x70, 0x23,
                0x37, 0x34, 0x53, 0x29, 0x73, 0x43, 0x36, 0x33
            };
            byte[] baseKey =
            {
                0xF1, 0x70, 0xCE, 0xA4, 0xDF, 0xCE, 0xA3, 0xE1, 0xA5, 0xD8, 0xC7, 0x0B, 0xD1
            };
            var final = new byte[dbKey.Length];
            for (var i = 0; i < dbKey.Length; i++)
            {
                final[i] = (byte)(dbKey[i] ^ baseKey[i % 13]);
            }
            return final;
        }

        private static byte[] Utf8Z(string text)
        {
            var body = Encoding.UTF8.GetBytes(text);
            var buffer = new byte[body.Length + 1];
            Array.Copy(body, buffer, body.Length);
            return buffer;
        }

        private static string MarshalString(IntPtr pointer)
        {
            if (pointer == IntPtr.Zero)
            {
                return null;
            }

            var length = 0;
            while (Marshal.ReadByte(pointer, length) != 0)
            {
                length++;
            }
            var buffer = new byte[length];
            Marshal.Copy(pointer, buffer, 0, length);
            return Encoding.UTF8.GetString(buffer);
        }
    }
}
