using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace AchievementTracker
{
    public static class DiagnosticsService
    {
        public static void Export(string destinationPath)
        {
            string destination = Path.GetFullPath(destinationPath);
            string directory = Path.GetDirectoryName(destination)
                ?? throw new InvalidOperationException("The selected export path has no parent directory.");
            Directory.CreateDirectory(directory);
            string temporaryPath = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";

            AppLog.WriteInfo("diagnostics-export-started");
            try
            {
                using (ZipArchive archive = ZipFile.Open(temporaryPath, ZipArchiveMode.Create))
                {
                    AddText(archive, "diagnostics.txt", BuildReport());
                    AddText(archive, "README.txt",
                        "This export contains masked app and system diagnostics plus the tracker's own event log, if available.\r\n" +
                        "It does not include the Steam API key, tracked game names or App IDs, save files, or screenshots.\r\n" +
                        "The app log records event codes and exception types only; it does not record file paths or exception messages.\r\n");
                    AddLog(archive, AppLog.LogPath, "logs/tracker.log");
                    AddLog(archive, AppLog.PreviousLogPath, "logs/tracker.previous.log");
                }

                File.Move(temporaryPath, destination, true);
                AppLog.WriteInfo("diagnostics-export-completed");
            }
            catch
            {
                try
                {
                    if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceError("Could not remove incomplete diagnostics export: " + ex.GetType().Name);
                }
                throw;
            }
        }

        private static string BuildReport()
        {
            AppSettings settings = AppSettings.Current;
            List<TrackedGame> games = Program.GetTrackedGamesSnapshot();
            List<UnlockEntry> history = UnlockHistory.Snapshot();
            UnlockEntry? latest = history.FirstOrDefault();
            Version? version = Assembly.GetEntryAssembly()?.GetName().Version;
            StringBuilder report = new StringBuilder();

            report.AppendLine("Achievement Tracker diagnostics");
            report.AppendLine("Generated UTC: " + DateTime.UtcNow.ToString("O"));
            report.AppendLine();
            report.AppendLine("Application");
            report.AppendLine("Version: " + (version?.ToString() ?? "unknown"));
            report.AppendLine(".NET runtime: " + RuntimeInformation.FrameworkDescription);
            report.AppendLine("Process architecture: " + RuntimeInformation.ProcessArchitecture);
            report.AppendLine("64-bit process: " + Environment.Is64BitProcess);
            report.AppendLine();
            report.AppendLine("System");
            report.AppendLine("Windows: " + RuntimeInformation.OSDescription);
            report.AppendLine("OS version: " + Environment.OSVersion.VersionString);
            report.AppendLine();
            report.AppendLine("Tracker");
            report.AppendLine("Tracked games: " + games.Count);
            report.AppendLine("Games with valid numeric App IDs: " + games.Count(game => uint.TryParse(game.AppId, out _)));
            report.AppendLine("Achievement names loaded: " + Program.achievementNames.Count);
            report.AppendLine("Achievement icons loaded: " + Program.achievementIcons.Count);
            report.AppendLine("Active achievement watchers: " + Program.ActiveWatcherCount);
            report.AppendLine("Watcher setup failures: " + Program.WatcherSetupFailures);
            report.AppendLine("Steam API key configured: " + (!string.IsNullOrWhiteSpace(settings.SteamApiKey) ? "yes (value excluded)" : "no"));
            report.AppendLine("Unlock history entries: " + history.Count);
            report.AppendLine("Most recent unlock UTC: " + (latest == null ? "none" : latest.TimeUtc.ToString("O")));
            report.AppendLine();
            report.AppendLine("Notifications");
            report.AppendLine("Desktop popup enabled: " + settings.DesktopPopup);
            report.AppendLine("Native Windows notification enabled: " + settings.NativeWindowsNotifications);
            report.AppendLine("OBS overlay enabled: " + settings.ObsOverlay);
            report.AppendLine("OBS overlay server running: " + OverlayServer.IsRunning);
            report.AppendLine("OBS overlay start error present: " + (!string.IsNullOrWhiteSpace(OverlayServer.LastError)));
            report.AppendLine("Popup style: " + settings.PopupStyle);
            report.AppendLine("Progress notifications enabled: " + settings.ProgressNotifications);
            report.AppendLine();
            report.AppendLine("Backup");
            report.AppendLine("Backup folder configured: " + (!string.IsNullOrWhiteSpace(settings.BackupFolder) ? "yes (path excluded)" : "no"));
            report.AppendLine("Automatic backup enabled: " + settings.AutoBackup);
            report.AppendLine("Last backup UTC: " + (settings.LastBackupUtc == DateTime.MinValue ? "none" : settings.LastBackupUtc.ToString("O")));
            report.AppendLine("Most recent backup result this session: " +
                (BackupService.LastMessage.Length == 0 ? "not run" : BackupService.LastOk ? "success" : "failure"));
            report.AppendLine();
            report.AppendLine("Logging");
            report.AppendLine("Current log available: " + AppLog.IsAvailable);
            report.AppendLine("Log write error type: " + AppLog.LastErrorType);

            return report.ToString();
        }

        private static void AddText(ZipArchive archive, string entryName, string text)
        {
            ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
            using StreamWriter writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(text);
        }

        private static void AddLog(ZipArchive archive, string path, string entryName)
        {
            if (!File.Exists(path)) return;
            ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Fastest);
            using FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using Stream output = entry.Open();
            input.CopyTo(output);
        }
    }
}
