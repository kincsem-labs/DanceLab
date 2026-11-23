using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace DanceLab.Runtime
{
    /// <summary>One performer row from the game's live formation table.</summary>
    public struct LiveFormationRow
    {
        public int positionId;
        public int charaId;
        public int dressId;
        public int dressColor;
    }

    /// <summary>One performer row from the game's live permission table.</summary>
    public struct LivePermissionRow
    {
        public int musicId;
        public int charaId;
    }

    /// <summary>One dress row, carrying the body type that picks the body prefab.</summary>
    public struct LiveDressRow
    {
        public int id;
        public int charaId;
        public int bodyType;
        public int bodyTypeSub;

        /// <summary>The dress colour the game picked, as hex without a leading hash.</summary>
        public string dressColorMain;
    }

    /// <summary>
    /// Reads the installed game's master database. The master file is a plain
    /// sqlite database, so it opens with the same sqlite3 library the meta
    /// database uses, without an encryption key.
    /// </summary>
    public sealed class MasterDb : IDisposable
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

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_prepare_v2")]
        private static extern int SqlitePrepare(IntPtr db, byte[] sql, int sqlLen, out IntPtr statement, IntPtr tail);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_step")]
        private static extern int SqliteStep(IntPtr statement);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_int64")]
        private static extern long SqliteColumnInt64(IntPtr statement, int column);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_text")]
        private static extern IntPtr SqliteColumnText(IntPtr statement, int column);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_finalize")]
        private static extern int SqliteFinalize(IntPtr statement);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_close")]
        private static extern int SqliteClose(IntPtr db);

        private IntPtr handle;

        /// <summary>Opens the master database read only, or returns null when it is absent.</summary>
        public static MasterDb Open(string persistentRoot)
        {
            if (string.IsNullOrEmpty(persistentRoot))
            {
                return null;
            }

            var path = System.IO.Path.Combine(persistentRoot, "master", "master.mdb");
            if (!System.IO.File.Exists(path))
            {
                UnityEngine.Debug.LogWarning($"[dancelab] master database not found: {path}");
                return null;
            }

            var rc = SqliteOpen(Utf8Z(path), out var db, SqliteOpenReadOnly, IntPtr.Zero);
            if (rc != SqliteOk)
            {
                UnityEngine.Debug.LogWarning($"[dancelab] master database open failed ({rc}): {path}");
                return null;
            }

            return new MasterDb { handle = db };
        }

        /// <summary>
        /// Reads the game's recommended formation for one concert. The table is the
        /// game's own answer to who stands where, so no shipped cast file is needed.
        /// </summary>
        public List<LiveFormationRow> RecommendedFormation(int musicId)
        {
            var rows = new List<LiveFormationRow>();
            var sql = Utf8Z(
                "SELECT position_id, chara_id, dress_id, dress_color FROM live_recommend_formation " +
                $"WHERE music_id = {musicId} ORDER BY position_id");
            if (!Query(sql, statement =>
            {
                rows.Add(new LiveFormationRow
                {
                    positionId = (int)SqliteColumnInt64(statement, 0),
                    charaId = (int)SqliteColumnInt64(statement, 1),
                    dressId = (int)SqliteColumnInt64(statement, 2),
                    dressColor = (int)SqliteColumnInt64(statement, 3)
                });
            }))
            {
                return rows;
            }

            return rows;
        }

        /// <summary>Reads the characters the game allows in one concert.</summary>
        public List<LivePermissionRow> Permission(int musicId)
        {
            var rows = new List<LivePermissionRow>();
            var sql = Utf8Z($"SELECT music_id, chara_id FROM live_permission_data WHERE music_id = {musicId}");
            if (!Query(sql, statement =>
            {
                rows.Add(new LivePermissionRow
                {
                    musicId = (int)SqliteColumnInt64(statement, 0),
                    charaId = (int)SqliteColumnInt64(statement, 1)
                });
            }))
            {
                return rows;
            }

            return rows;
        }

        /// <summary>Reads one dress row, which carries the body type used to pick a prefab.</summary>
        public LiveDressRow Dress(int dressId)
        {
            var row = new LiveDressRow();
            var sql = Utf8Z(
                "SELECT id, chara_id, body_type, body_type_sub, dress_color_main FROM dress_data " +
                $"WHERE id = {dressId} LIMIT 1");
            Query(sql, statement =>
            {
                row.id = (int)SqliteColumnInt64(statement, 0);
                row.charaId = (int)SqliteColumnInt64(statement, 1);
                row.bodyType = (int)SqliteColumnInt64(statement, 2);
                row.bodyTypeSub = (int)SqliteColumnInt64(statement, 3);
                row.dressColorMain = MarshalString(SqliteColumnText(statement, 4));
            });
            return row;
        }

        /// <summary>Reads the race dress each character wears in a live concert.</summary>
        public LiveDressRow RaceDress(int charaId)
        {
            var row = new LiveDressRow();
            var sql = Utf8Z(
                "SELECT id, chara_id, body_type, body_type_sub, dress_color_main FROM dress_data " +
                $"WHERE chara_id = {charaId} AND use_race = 1 ORDER BY id LIMIT 1");
            Query(sql, statement =>
            {
                row.id = (int)SqliteColumnInt64(statement, 0);
                row.charaId = (int)SqliteColumnInt64(statement, 1);
                row.bodyType = (int)SqliteColumnInt64(statement, 2);
                row.bodyTypeSub = (int)SqliteColumnInt64(statement, 3);
                row.dressColorMain = MarshalString(SqliteColumnText(statement, 4));
            });
            return row;
        }

        /// <summary>
        /// Lists the characters the install dresses for a live concert, in the
        /// order the game stores them. A concert with no stored cast lets the
        /// player choose from these.
        /// </summary>
        public List<int> LiveDressOwners()
        {
            var owners = new List<int>();
            var sql = Utf8Z(
                "SELECT DISTINCT chara_id FROM dress_data " +
                "WHERE chara_id > 0 AND (use_live = 1 OR use_live_theater = 1) ORDER BY chara_id");
            Query(sql, statement =>
            {
                var charaId = (int)SqliteColumnInt64(statement, 0);
                if (charaId > 0 && !owners.Contains(charaId))
                {
                    owners.Add(charaId);
                }
            });
            return owners;
        }

        private bool Query(byte[] sql, Action<IntPtr> onRow)
        {
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            var rc = SqlitePrepare(handle, sql, sql.Length, out var statement, IntPtr.Zero);
            if (rc != SqliteOk)
            {
                UnityEngine.Debug.LogWarning("[dancelab] master database query failed");
                return false;
            }

            while (SqliteStep(statement) == SqliteRow)
            {
                onRow(statement);
            }

            SqliteFinalize(statement);
            return true;
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero)
            {
                SqliteClose(handle);
                handle = IntPtr.Zero;
            }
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
