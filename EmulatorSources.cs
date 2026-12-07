using System;
using System.Collections.Generic;
using System.IO;

namespace AchievementTracker
{
    public static class EmulatorSources
    {
        public static readonly (string Label, string Sub, bool CreateMissing)[] PublicIniRoots =
        {
            ("CODEX", @"Steam\CODEX", true),
            ("RUNE", @"Steam\RUNE", true),
            ("CPY", @"Steam\CPY", true),
            ("FLT", @"Steam\FLT", true),
            ("TENOKE", @"Steam\TENOKE", true),
            ("OnlineFix", "OnlineFix", true),
            ("RLD!", @"Steam\RLD!", false)
        };

        public static readonly (string Label, string Sub, bool CreateMissing)[] AppDataIniRoots =
        {
            ("RLD!", @"Steam\RLD!", false)
        };

        public static string PublicDir =>
            Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public";

        public static string AppDataDir =>
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        public static List<(string Label, string Root, bool CreateMissing)> IniRoots()
        {
            List<(string, string, bool)> roots = new List<(string, string, bool)>();
            foreach (var source in PublicIniRoots)
                roots.Add((source.Label, Path.Combine(PublicDir, "Documents", source.Sub), source.CreateMissing));
            foreach (var source in AppDataIniRoots)
                roots.Add((source.Label, Path.Combine(AppDataDir, source.Sub), source.CreateMissing));
            return roots;
        }

        public static List<(string Label, string Dir, bool CreateMissing)> IniDirs(string appId)
        {
            List<(string, string, bool)> dirs = new List<(string, string, bool)>();
            foreach (var root in IniRoots())
                dirs.Add((root.Label, Path.Combine(root.Root, appId), root.CreateMissing));
            return dirs;
        }

        public static List<(string Label, string Root)> EmpressRoots()
        {
            return new List<(string, string)>
            {
                ("EMPRESS", Path.Combine(PublicDir, "Documents", "EMPRESS")),
                ("EMPRESS", Path.Combine(AppDataDir, "EMPRESS")),
                ("EMPRESS", Path.Combine(AppDataDir, "EMPRESS", "remote"))
            };
        }

        public static List<(string Label, string Dir)> EmpressDirs(string appId)
        {
            List<(string, string)> dirs = new List<(string, string)>();
            foreach (var root in EmpressRoots())
                dirs.Add((root.Label, Path.Combine(root.Root, appId)));
            return dirs;
        }

        public static List<string> FindFilesNamed(string directory, string fileName)
        {
            List<string> found = new List<string>();
            try
            {
                foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                {
                    if (string.Equals(Path.GetFileName(file), fileName, StringComparison.OrdinalIgnoreCase))
                        found.Add(file);
                }
            }
            catch { }
            return found;
        }
    }
}
