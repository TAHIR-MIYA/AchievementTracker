using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace AchievementTracker
{
    public enum AchievementHealthSeverity
    {
        Healthy,
        Warning,
        Error
    }

    public sealed class AchievementHealthItem
    {
        public string Source { get; set; } = "";
        public string Path { get; set; } = "";
        public string Message { get; set; } = "";
        public AchievementHealthSeverity Severity { get; set; }
        public bool CanRestoreFromBackup { get; set; }
        public string FixId { get; set; } = "";       // set on tracking checks that have a one-click fix
        public string FixLabel { get; set; } = "";    // the button text for that fix
        public long FileLength { get; set; }
        public DateTime FileLastWriteUtc { get; set; }
    }

    public sealed class AchievementRepairCandidate
    {
        public string BackupPath { get; set; } = "";
        public DateTime BackupTime { get; set; }
        public RestoreGroup Group { get; set; } = new RestoreGroup();
    }

    public static class AchievementHealthService
    {
        public static List<AchievementHealthItem> Scan(TrackedGame game)
        {
            List<AchievementHealthItem> results = new List<AchievementHealthItem>();
            if (!uint.TryParse(game.AppId, out _))
            {
                results.Add(new AchievementHealthItem
                {
                    Source = "Tracked game",
                    Message = "The Steam App ID is invalid.",
                    Severity = AchievementHealthSeverity.Error
                });
                return results;
            }

            HashSet<string> scannedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string Label, string Dir) folder in Program.GetAchievementFolders(game.AppId))
            {
                string jsonPath = Path.Combine(folder.Dir, "achievements.json");
                if (File.Exists(jsonPath))
                {
                    ScanFile(results, scannedFiles, folder.Label, jsonPath, isShared: false);
                }

                if (!Directory.Exists(folder.Dir)) continue;
                try
                {
                    foreach (string file in Directory.EnumerateFiles(folder.Dir, "*", SearchOption.AllDirectories))
                    {
                        if (string.Equals(Path.GetExtension(file), ".json", StringComparison.OrdinalIgnoreCase)) continue;
                        string fileName = Path.GetFileName(file);
                        if (fileName.IndexOf("achievement", StringComparison.OrdinalIgnoreCase) < 0 &&
                            fileName.IndexOf("stats", StringComparison.OrdinalIgnoreCase) < 0 &&
                            file.IndexOf(Path.DirectorySeparatorChar + "Stats" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        ScanFile(results, scannedFiles, folder.Label, file, isShared: false);
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                {
                    results.Add(new AchievementHealthItem
                    {
                        Source = folder.Label,
                        Path = folder.Dir,
                        Message = "Could not inspect this folder: " + ex.Message,
                        Severity = AchievementHealthSeverity.Error
                    });
                }
            }

            ScanGseFiles(game.AppId, results, scannedFiles);
            if (results.Count == 0)
            {
                results.Add(new AchievementHealthItem
                {
                    Source = "Achievement data",
                    Message = "No supported achievement files were found. This is normal if the game has no local emulator data.",
                    Severity = AchievementHealthSeverity.Warning
                });
            }
            return results;
        }

        public static AchievementRepairCandidate? FindLatestValidBackup(TrackedGame game, AchievementHealthItem issue)
        {
            if (!issue.CanRestoreFromBackup || issue.Path.Length == 0) return null;
            List<TrackedGame> games = new List<TrackedGame> { game };

            foreach (BackupFileInfo backup in RestoreService.ListBackups(AppSettings.Current.BackupFolder))
            {
                List<RestoreGroup>? plan = RestoreService.LoadPlan(backup.Path, games, out _);
                if (plan == null) continue;

                foreach (RestoreGroup group in plan)
                {
                    if (!group.Allowed || group.Item.Kind != "achievement" ||
                        !string.Equals(group.Item.AppId, game.AppId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    List<(string EntryName, string Target)> matchingFiles = group.Files
                        .Where(file => string.Equals(file.Target, issue.Path, StringComparison.OrdinalIgnoreCase))
                        .Take(1)
                        .ToList();
                    if (matchingFiles.Count == 0 ||
                        !IsValidBackupEntry(backup.Path, matchingFiles[0].EntryName, issue.Path))
                        continue;

                    group.Files = matchingFiles;
                    group.Checked = true;
                    return new AchievementRepairCandidate
                    {
                        BackupPath = backup.Path,
                        BackupTime = backup.Time,
                        Group = group
                    };
                }
            }
            return null;
        }

        private static void ScanGseFiles(string appId, List<AchievementHealthItem> results, HashSet<string> scannedFiles)
        {
            string prefix = appId + "_";
            HashSet<string> knownAchievements = new HashSet<string>(
                Program.achievementNames.Keys
                    .Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Select(key => key.Substring(prefix.Length)),
                StringComparer.OrdinalIgnoreCase);
            if (knownAchievements.Count == 0) return;

            List<(string Label, string Dir)> folders;
            try
            {
                folders = Program.GetGseAchievementFolders();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                results.Add(new AchievementHealthItem
                {
                    Source = "GSE shared files",
                    Message = "Could not inspect shared achievement folders: " + ex.Message,
                    Severity = AchievementHealthSeverity.Error
                });
                return;
            }

            foreach ((string Label, string Dir) folder in folders)
            {
                string path = Path.Combine(folder.Dir, "achievements.json");
                if (!File.Exists(path) || !TryContainsGameAchievement(path, knownAchievements)) continue;
                ScanFile(results, scannedFiles, "GSE (shared file)", path, isShared: true);
            }
        }

        private static bool IsValidBackupEntry(string backupPath, string entryName, string targetPath)
        {
            try
            {
                using ZipArchive archive = ZipFile.OpenRead(backupPath);
                ZipArchiveEntry? entry = archive.GetEntry(entryName);
                if (entry == null) return false;
                using Stream stream = entry.Open();
                if (string.Equals(Path.GetExtension(targetPath), ".json", StringComparison.OrdinalIgnoreCase))
                {
                    using JsonDocument document = JsonDocument.Parse(stream);
                    return document.RootElement.ValueKind == JsonValueKind.Object &&
                           CountJsonAchievements(document.RootElement) > 0;
                }

                using StreamReader reader = new StreamReader(stream);
                return AchievementIni.ReadWithTimes(reader).Count > 0;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is JsonException || ex is InvalidDataException ||
                                       ex is System.Security.SecurityException)
            {
                return false;
            }
        }

        private static bool TryContainsGameAchievement(string path, HashSet<string> knownAchievements)
        {
            try
            {
                using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using JsonDocument document = JsonDocument.Parse(stream);
                if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
                return knownAchievements.Any(name => document.RootElement.TryGetProperty(name, out _));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is JsonException || ex is System.Security.SecurityException)
            {
                return false;
            }
        }

        private static void ScanFile(
            List<AchievementHealthItem> results,
            HashSet<string> scannedFiles,
            string source,
            string path,
            bool isShared)
        {
            string fullPath = Path.GetFullPath(path);
            if (!scannedFiles.Add(fullPath)) return;

            long fileLength = 0;
            DateTime fileLastWriteUtc = DateTime.MinValue;
            try
            {
                FileInfo info = new FileInfo(fullPath);
                fileLength = info.Length;
                fileLastWriteUtc = info.LastWriteTimeUtc;

                if (string.Equals(Path.GetExtension(fullPath), ".json", StringComparison.OrdinalIgnoreCase))
                {
                    using FileStream stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using JsonDocument document = JsonDocument.Parse(stream);
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException("The JSON root must be an object.");

                    int count = CountJsonAchievements(document.RootElement);
                    results.Add(new AchievementHealthItem
                    {
                        Source = source,
                        Path = fullPath,
                        Message = count > 0 ? count + " achievement entries are readable." : "No supported achievement entries were found.",
                        Severity = count > 0 ? AchievementHealthSeverity.Healthy : AchievementHealthSeverity.Warning,
                        FileLength = fileLength,
                        FileLastWriteUtc = fileLastWriteUtc
                    });
                    return;
                }

                int iniCount = AchievementIni.ReadWithTimes(fullPath).Count;
                results.Add(new AchievementHealthItem
                {
                    Source = source,
                    Path = fullPath,
                    Message = iniCount > 0 ? iniCount + " achievement entries are readable." : "No supported achievement entries were found.",
                    Severity = iniCount > 0 ? AchievementHealthSeverity.Healthy : AchievementHealthSeverity.Warning,
                    FileLength = fileLength,
                    FileLastWriteUtc = fileLastWriteUtc
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is JsonException || ex is InvalidDataException ||
                                       ex is System.Security.SecurityException)
            {
                results.Add(new AchievementHealthItem
                {
                    Source = source,
                    Path = fullPath,
                    Message = isShared
                        ? "Could not read this shared file. Restore it from Backup > Restore to avoid overwriting other games. " + ex.Message
                        : "Could not read this achievement file: " + ex.Message,
                    Severity = AchievementHealthSeverity.Error,
                    CanRestoreFromBackup = !isShared,
                    FileLength = fileLength,
                    FileLastWriteUtc = fileLastWriteUtc
                });
            }
        }

        private static int CountJsonAchievements(JsonElement root)
        {
            int count = 0;
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.True || property.Value.ValueKind == JsonValueKind.False)
                {
                    count++;
                }
                else if (property.Value.ValueKind == JsonValueKind.Object &&
                         property.Value.TryGetProperty("earned", out JsonElement earned) &&
                         (earned.ValueKind == JsonValueKind.True || earned.ValueKind == JsonValueKind.False))
                {
                    count++;
                }
            }
            return count;
        }
    }
}
