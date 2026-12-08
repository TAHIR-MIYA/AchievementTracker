using System;
using System.Collections.Generic;
using System.Linq;

namespace AchievementTracker
{
    /// <summary>
    /// Answers "why is this game not tracked (right)?": are the achievement names loaded, does the Library
    /// count agree with the files, are the watchers running, are popups on, is the install folder known.
    /// Reading only: nothing is changed. Items that carry a FixId can be fixed with one button in the
    /// Game Health window; none of the fixes touch a game's own files.
    /// </summary>
    public static class TrackingHealthService
    {
        public const string FixReloadNames = "reload-names";
        public const string FixRebuildProgress = "rebuild-progress";
        public const string FixRestartWatchers = "restart-watchers";

        public static List<AchievementHealthItem> Run(TrackedGame game)
        {
            List<AchievementHealthItem> items = new List<AchievementHealthItem>();
            if (!uint.TryParse(game.AppId, out _)) return items;   // the file scan already reports an invalid App ID

            // 1. achievement names (they come from Steam and are needed to count and show unlocks)
            bool hasNames = Program.GetProgress(game.AppId, out int libraryUnlocked, out int total) && total > 0;
            if (!hasNames)
            {
                items.Add(new AchievementHealthItem
                {
                    Source = "Tracking  ·  Names",
                    Message = "No achievement names are loaded, so unlocks cannot be counted or shown.",
                    Severity = AchievementHealthSeverity.Error,
                    FixId = FixReloadNames,
                    FixLabel = "Reload names"
                });
            }
            else
            {
                items.Add(new AchievementHealthItem
                {
                    Source = "Tracking  ·  Names",
                    Message = total + " achievement names are loaded.",
                    Severity = AchievementHealthSeverity.Healthy
                });
            }

            // 2. does the Library count agree with what the files say right now?
            HashSet<string> fromFiles = Program.ScanUnlockedFromFiles(game.AppId, out int filesRead);
            if (filesRead > 0 && hasNames)
            {
                int fileUnlocked = fromFiles.Count(key => Program.achievementNames.ContainsKey(key));
                if (fileUnlocked != libraryUnlocked)
                {
                    items.Add(new AchievementHealthItem
                    {
                        Source = "Tracking  ·  Progress",
                        Message = "The Library counts " + libraryUnlocked + " unlocked, but the files show " + fileUnlocked + ".",
                        Severity = AchievementHealthSeverity.Error,
                        FixId = FixRebuildProgress,
                        FixLabel = "Rebuild progress"
                    });
                }
                else
                {
                    items.Add(new AchievementHealthItem
                    {
                        Source = "Tracking  ·  Progress",
                        Message = "The Library matches the files: " + libraryUnlocked + " of " + total + " unlocked.",
                        Severity = AchievementHealthSeverity.Healthy
                    });
                }
            }

            // 3. watchers (they notice new unlocks)
            if (Program.ActiveWatcherCount == 0)
            {
                items.Add(new AchievementHealthItem
                {
                    Source = "Tracking  ·  Watchers",
                    Message = "No file watchers are running, so new unlocks would not be noticed.",
                    Severity = AchievementHealthSeverity.Error,
                    FixId = FixRestartWatchers,
                    FixLabel = "Restart watchers"
                });
            }
            else
            {
                items.Add(new AchievementHealthItem
                {
                    Source = "Tracking  ·  Watchers",
                    Message = "Watching for new unlocks.",
                    Severity = AchievementHealthSeverity.Healthy
                });
            }

            // 4. popups
            AppSettings settings = AppSettings.Current;
            if (!settings.DesktopPopup && !settings.ObsOverlay && !settings.NativeWindowsNotifications)
            {
                items.Add(new AchievementHealthItem
                {
                    Source = "Tracking  ·  Popups",
                    Message = "Every popup type is turned off in Settings, so unlocks show nothing.",
                    Severity = AchievementHealthSeverity.Warning
                });
            }

            // 5. play time needs the game's folder, or at least a matching name
            if (string.IsNullOrWhiteSpace(game.InstallDir))
            {
                items.Add(new AchievementHealthItem
                {
                    Source = "Tracking  ·  Play time",
                    Message = "Install folder unknown: play time is matched by name only. Use Detect from .exe in the Library.",
                    Severity = AchievementHealthSeverity.Warning
                });
            }

            return items;
        }

        /// <summary>Tracking checks first, then the file checks.</summary>
        public static List<AchievementHealthItem> ScanAll(TrackedGame game)
        {
            List<AchievementHealthItem> all = Run(game);
            all.AddRange(AchievementHealthService.Scan(game));
            return all;
        }
    }
}
