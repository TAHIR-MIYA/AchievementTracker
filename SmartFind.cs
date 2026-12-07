using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AchievementTracker
{
    public class FoundGame
    {
        public string AppId { get; set; } = "";
        public string Source { get; set; } = "";   // where it was found, e.g. "OnlineFix"
    }

    /// <summary>
    /// Looks through the emulator folders for games that already have achievement files
    /// but are not tracked yet. It only reads folder and file names; nothing is changed.
    /// </summary>
    public static class SmartFind
    {
        public static List<FoundGame> Scan(IEnumerable<string> trackedAppIds)
        {
            HashSet<string> tracked = new HashSet<string>(trackedAppIds);
            Dictionary<string, FoundGame> found = new Dictionary<string, FoundGame>();

            foreach (var source in EmulatorSources.IniRoots())
                ScanRoot(source.Root, source.Label, tracked, found);

            foreach (var source in EmulatorSources.EmpressRoots())
                ScanRoot(source.Root, source.Label, tracked, found);

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            ScanRoot(Path.Combine(appData, "Goldberg SteamEmu Saves"), "Goldberg", tracked, found);
            ScanRoot(Path.Combine(appData, "GSE Saves"), "GSE Saves", tracked, found);

            return found.Values.OrderBy(f => long.TryParse(f.AppId, out long id) ? id : long.MaxValue).ToList();
        }

        private static void ScanRoot(string root, string label, HashSet<string> tracked, Dictionary<string, FoundGame> found)
        {
            try
            {
                if (!Directory.Exists(root)) return;
                foreach (string dir in Directory.EnumerateDirectories(root))
                {
                    string id = Path.GetFileName(dir);
                    if (id.Length == 0 || id.Length > 10 || !id.All(char.IsDigit)) continue;
                    if (id == "480" || id == "0") continue;          // 480 is Valve's test app, 0 is not a game
                    if (tracked.Contains(id)) continue;
                    if (!HasAchievementFile(dir)) continue;

                    if (found.TryGetValue(id, out FoundGame? existing))
                    {
                        if (!existing.Source.Contains(label)) existing.Source += ", " + label;
                    }
                    else
                    {
                        found[id] = new FoundGame { AppId = id, Source = label };
                    }
                }
            }
            catch { }   // a folder we may not read: skip it
        }

        private static bool HasAchievementFile(string directory)
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileName(file).ToLowerInvariant();
                    if (name.Contains("achievement")) return true;
                }
            }
            catch { }
            return false;
        }
    }
}
