namespace DanceLab.Runtime
{
    /// <summary>
    /// Single owner of the local game-install path: the run-time override first,
    /// then the path the launcher wrote into Config.json, then the conventional
    /// Persistent data folder under the user profile.
    /// </summary>
    public static class GameStageLocator
    {
        public static string Resolve()
        {
            var overrideRoot = System.Environment.GetEnvironmentVariable("DANCE_DATA_ROOT");
            if (!string.IsNullOrEmpty(overrideRoot))
            {
                return overrideRoot;
            }

            var launcherRoot = LauncherBridge.LoadMainPath();
            if (!string.IsNullOrEmpty(launcherRoot))
            {
                return launcherRoot;
            }

            return System.Environment.GetFolderPath(
                       System.Environment.SpecialFolder.UserProfile) +
                   "/Umamusume/umamusume_Data/Persistent";
        }
    }
}
