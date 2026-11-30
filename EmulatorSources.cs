using System;

namespace AchievementTracker
{
    /// <summary>
    /// One place that lists the emulator folders the tracker reads.
    /// To support another INI-style emulator, add one row to PublicIniRoots.
    /// </summary>
    public static class EmulatorSources
    {
        // Folders below %PUBLIC%\Documents that hold one sub-folder per App ID with achievements.ini / stats.ini.
        public static readonly (string Label, string Sub)[] PublicIniRoots =
        {
            ("CODEX", @"Steam\CODEX"),
            ("RUNE", @"Steam\RUNE"),
            ("CPY", @"Steam\CPY"),       // CPY releases use the CODEX emulator and keep the same format
            ("FLT", @"Steam\FLT"),
            ("TENOKE", @"Steam\TENOKE"),
            ("OnlineFix", "OnlineFix")
        };

        public static string PublicDir =>
            Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public";
    }
}
