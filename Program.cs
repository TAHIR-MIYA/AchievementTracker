using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AchievementTracker
{
    class Program
    {
        static string dictionaryPath = AppPaths.UserDataFile("achievement_dictionary.json");
        static string iconsPath = AppPaths.UserDataFile("achievement_icons.json");

        public static ConcurrentDictionary<string, string> achievementNames = new ConcurrentDictionary<string, string>();
        public static ConcurrentDictionary<string, string> achievementIcons = new ConcurrentDictionary<string, string>();

        public static Dictionary<string, string> GetAchievementNamesForGame(string appId)
        {
            string prefix = appId + "_";
            var result = new Dictionary<string, string>();
            foreach (var kvp in achievementNames)
            {
                if (kvp.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    result[kvp.Key] = kvp.Value;
                }
            }
            return result;
        }

        public static Dictionary<string, string> GetAchievementIconsForGame(string appId)
        {
            string prefix = appId + "_";
            var result = new Dictionary<string, string>();
            foreach (var kvp in achievementIcons)
            {
                if (kvp.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    result[kvp.Key] = kvp.Value;
                }
            }
            return result;
        }
        // ---- PROGRESS: how many of a game's achievements are unlocked (shown in the Library) ----
        public static event EventHandler? ProgressChanged;
        static readonly ConcurrentDictionary<string, (int Unlocked, int Total, long Tick)> progressCache = new ConcurrentDictionary<string, (int Unlocked, int Total, long Tick)>();

        static void NotifyProgressChanged()
        {
            progressCache.Clear();
            ProgressChanged?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>False if the game's total isn't known yet (the names load from Steam).</summary>
        public static bool GetProgress(string appId, out int unlocked, out int total)
        {
            long now = Environment.TickCount64;
            if (progressCache.TryGetValue(appId, out (int Unlocked, int Total, long Tick) cached) && now - cached.Tick < 1500)
            {
                unlocked = cached.Unlocked;
                total = cached.Total;
                return total > 0;
            }

            unlocked = 0;
            total = 0;
            try
            {
                string prefix = appId + "_";
                total = achievementNames.Keys.Count(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                unlocked = Math.Min(total, previousState.Count(entry => entry.Value && entry.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
            }
            catch
            {
                unlocked = 0;
                total = 0;   // the name list was being updated at that moment; try again on the next paint
            }
            progressCache[appId] = (unlocked, total, now);
            return total > 0;
        }

        /// <summary>
        /// Reads a game's achievement files from scratch (the live state is not touched) and returns the keys
        /// of the unlocked achievements, plus how many files could be read. Used by Game Health.
        /// </summary>
        public static HashSet<string> ScanUnlockedFromFiles(string appId, out int filesRead)
        {
            HashSet<string> unlocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int read = 0;
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            void ReadJson(string file, bool onlyKnown)
            {
                try
                {
                    using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var sr = new StreamReader(fs);
                    using JsonDocument doc = JsonDocument.Parse(sr.ReadToEnd());
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
                    read++;
                    foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
                    {
                        if (ExtractAchievementStatus(prop.Value) &&
                            (!onlyKnown || achievementNames.ContainsKey(appId + "_" + prop.Name)))
                            unlocked.Add(appId + "_" + prop.Name);
                    }
                }
                catch { }
            }

            foreach (string file in EmulatorSources.FindFilesNamed(Path.Combine(appData, "Goldberg SteamEmu Saves", appId), "achievements.json"))
                ReadJson(file, false);

            try
            {
                string gseBase = Path.Combine(appData, "GSE Saves");
                if (Directory.Exists(gseBase))
                {
                    foreach (string dir in Directory.GetDirectories(gseBase))
                    {
                        string file = Path.Combine(dir, "achievements.json");
                        if (File.Exists(file)) ReadJson(file, true);
                    }
                }
            }
            catch { }

            foreach (var empress in EmulatorSources.EmpressDirs(appId))
            {
                foreach (string file in EmulatorSources.FindFilesNamed(empress.Dir, "achievements.json"))
                    ReadJson(file, false);
            }

            foreach (var source in EmulatorSources.IniDirs(appId))
            {
                foreach (string file in FindAchievementFiles(source.Dir))
                {
                    try
                    {
                        var entries = AchievementIni.ReadWithTimes(file);
                        read++;
                        foreach (var entry in entries)
                        {
                            if (entry.Value.Unlocked) unlocked.Add(appId + "_" + entry.Key);
                        }
                    }
                    catch { }
                }
            }

            filesRead = read;
            return unlocked;
        }

        /// <summary>Forgets what the Library remembers for a game and counts again from the files. Shows no popups.</summary>
        public static void RebuildProgress(string appId)
        {
            string prefix = appId + "_";
            foreach (string key in previousState.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
                previousState.TryRemove(key, out _);
            foreach (string key in ScanUnlockedFromFiles(appId, out _))
                previousState[key] = true;
            NotifyProgressChanged();
        }

        static DateTime suppressAlertsUntil = DateTime.MinValue;
        static bool AlertsSuppressed => DateTime.UtcNow < suppressAlertsUntil;

        // While files are being restored, unlocks found in them are remembered silently (no popups, no history).
        public static void SuppressAlertsFor(int seconds)
        {
            suppressAlertsUntil = DateTime.UtcNow.AddSeconds(seconds);
        }

        static string rarityPath = AppPaths.UserDataFile("achievement_rarity.json");
        static ConcurrentDictionary<string, double> achievementRarity = new ConcurrentDictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        static ConcurrentDictionary<string, bool> previousState = new ConcurrentDictionary<string, bool>();   // watchers run on several threads
        static ConcurrentDictionary<string, int> progressMilestones = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        static NotifyIcon? trayIcon;
        static string? pendingUpdateUrl;
        static Mutex? instanceMutex;            // held for the whole life of the app: only one copy may run
        static EventWaitHandle? showRequest;    // a second start sets this to ask the running copy to show its window
        static Control? uiMarshal;              // lets the listener thread reach the UI thread
        static MainWindow? dashboard;
        static List<FileSystemWatcher> activeWatchers = new List<FileSystemWatcher>();
        static readonly HttpClient httpClient = new HttpClient();

        public static int ActiveWatcherCount => activeWatchers.Count;
        public static int WatcherSetupFailures { get; private set; }

        [STAThread]
        static void Main(string[] args)
        {
            try
            {
                // Only one copy at a time (it lives in the tray, so a second start would double every popup).
                instanceMutex = new Mutex(true, @"Local\AchievementTracker.SingleInstance", out bool firstInstance);
                showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\AchievementTracker.ShowWindow");
                if (!firstInstance)
                {
                    showRequest.Set();   // ask the copy that is already running to show its window, then quit
                    return;
                }

                AppLog.Initialize();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                uiMarshal = new Control();
                _ = uiMarshal.Handle;    // create the handle now, so other threads can use BeginInvoke later
                Thread showListener = new Thread(() =>
                {
                    while (true)
                    {
                        showRequest.WaitOne();
                        try { uiMarshal.BeginInvoke(new Action(() => ShowDashboard())); } catch { }
                    }
                })
                { IsBackground = true, Name = "ShowWindowListener" };
                showListener.Start();

                SetupSystemTray();
                LoadTranslator();
                StartPopupWorker();
                ApplyOverlaySettings();

                dashboard = new MainWindow();
                UpdateWatchers(dashboard.GetTrackedGames());
                SessionTracker.Start();
                StartAutoUpdateCheck();

                TriggerDataDownload(dashboard.GetTrackedGames(), dashboard.SavedApiKey);
                StartupManager.RefreshPathIfEnabled();

                // Started at login (--minimized): stay in the tray and show the window only when asked.
                bool startHidden = args.Any(arg => string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase));
                if (startHidden) Application.Run(new ApplicationContext());
                else Application.Run(dashboard);
            }
            catch (Exception ex)
            {
                AppLog.WriteError("startup-failed", ex);
                MessageBox.Show(ex.ToString(), "Achievement Tracker startup error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        static void SetupSystemTray()
        {
            trayIcon = new NotifyIcon()
            {
                Icon = AppPaths.LoadIcon() ?? SystemIcons.Application,
                ContextMenuStrip = new ContextMenuStrip(),
                Visible = true,
                Text = "Universal Achievement Tracker"
            };

            trayIcon.DoubleClick += (s, e) => ShowDashboard();

            ToolStripMenuItem startItem = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true, Checked = StartupManager.IsEnabled() };
            startItem.Click += (s, e) =>
            {
                bool wanted = startItem.Checked;   // CheckOnClick has already flipped it
                if (!StartupManager.SetEnabled(wanted, out string error))
                {
                    startItem.Checked = !wanted;
                    MessageBox.Show(error, "Start with Windows", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
            trayIcon.ContextMenuStrip.Opening += (s, e) => startItem.Checked = StartupManager.IsEnabled();

            trayIcon.ContextMenuStrip.Items.Add("Open Dashboard", null, (s, e) => ShowDashboard());
            trayIcon.ContextMenuStrip.Items.Add("Open Activity", null, (s, e) => ShowDashboard(true));
            trayIcon.ContextMenuStrip.Items.Add("Toggle achievement overlay (Ctrl+Shift+K)", null,
                (s, e) => dashboard?.ToggleAchievementOverlay());
            trayIcon.ContextMenuStrip.Items.Add("Test popup", null, (s, e) => ShowTestPopup());
            trayIcon.ContextMenuStrip.Items.Add("Test milestone popup", null, (s, e) => ShowTestMilestone());
            trayIcon.ContextMenuStrip.Items.Add("-");
            trayIcon.ContextMenuStrip.Items.Add(startItem);
            trayIcon.ContextMenuStrip.Items.Add("Check for updates", null, (s, e) => CheckForUpdatesNow());
            trayIcon.BalloonTipClicked += (s, e) =>
            {
                if (pendingUpdateUrl != null) OpenUrl(pendingUpdateUrl);
            };
            trayIcon.BalloonTipClosed += (s, e) => pendingUpdateUrl = null;
            trayIcon.ContextMenuStrip.Items.Add("-");
            trayIcon.ContextMenuStrip.Items.Add("Exit Tracker", null, (s, e) =>
            {
                if (trayIcon != null) trayIcon.Visible = false;
                SessionTracker.Stop();
                OverlayServer.Stop();
                Environment.Exit(0);
            });
        }

        // Brings the window to the front (it may be hidden in the tray, or was never shown when started at login).
        public static void ShowDashboard(bool activityPage = false)
        {
            if (dashboard == null) return;
            dashboard.Show();
            dashboard.WindowState = FormWindowState.Normal;
            dashboard.Activate();
            if (activityPage) dashboard.ShowActivityPage();
        }

        public static void UpdateWatchers(List<TrackedGame> games)
        {
            WatcherSetupFailures = 0;
            foreach (var watcher in activeWatchers)
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
            activeWatchers.Clear();

            foreach (var game in games)
            {
                string appId = game.AppId.Trim();
                if (!uint.TryParse(appId, out _)) continue;
                game.AppId = appId;

                try
                {
                    // 1. WATCH GOLDBERG (standard location)
                    string goldbergDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Goldberg SteamEmu Saves", appId);
                    Directory.CreateDirectory(goldbergDir);
                    LoadBaselineState(appId, Path.Combine(goldbergDir, "achievements.json"));
                    AttachWatcher(goldbergDir, "*.json", (s, e) => OnAchievementFileChanged(s, e, appId));

                    // 1b. WATCH GSE SAVES (alternate location with numeric subfolders)
                    string gseBaseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GSE Saves");
                    Directory.CreateDirectory(gseBaseDir);
                    foreach (string dir in Directory.GetDirectories(gseBaseDir))
                    {
                        string file = Path.Combine(dir, "achievements.json");
                        if (File.Exists(file))
                        {
                            LoadBaselineState(appId, file, onlyKnownAchievements: true);
                        }
                    }
                    AttachWatcher(gseBaseDir, "achievements.json", (s, e) => OnAchievementFileChanged(s, e, appId, onlyKnownAchievements: true));

                    // 2. Watch each installed INI emulator root.
                    foreach (var source in EmulatorSources.IniDirs(appId))
                    {
                        string emuDir = source.Dir;
                        if (!source.CreateMissing && !Directory.Exists(Path.GetDirectoryName(emuDir))) continue;
                        Directory.CreateDirectory(emuDir);

                        // Pre-scan the whole folder (any depth, e.g. OnlineFix\<id>\Stats\Achievements.ini)
                        // so unlocks that already exist are not announced again and count in the Library.
                        foreach (string iniFile in FindAchievementFiles(emuDir))
                            ParseIniForBaseline(appId, iniFile);

                        // Watch the whole directory including subfolders to catch everything
                        AttachWatcher(emuDir, "*", (s, e) => {
                            string lowerName = e.Name?.ToLower() ?? "";
                            if (lowerName.Contains("achievement") || lowerName.Contains("stats"))
                                ParseIniForChanges(appId, e.FullPath);
                        });
                    }

                    // 3. Watch EMPRESS achievement files in its supported locations.
                    foreach (var empress in EmulatorSources.EmpressDirs(appId))
                    {
                        if (!Directory.Exists(Path.GetDirectoryName(empress.Dir))) continue;
                        Directory.CreateDirectory(empress.Dir);
                        foreach (string file in EmulatorSources.FindFilesNamed(empress.Dir, "achievements.json"))
                            LoadBaselineState(appId, file);
                        AttachWatcher(empress.Dir, "achievements.json",
                            (s, e) => OnAchievementFileChanged(s, e, appId));
                    }
                }
                catch (Exception ex)
                {
                    // One broken game entry (locked folder, no permission...) must never stop the app from starting.
                    WatcherSetupFailures++;
                    AppLog.WriteError("watcher-setup-failed", ex);
                }
            }
            // After loading all baseline states, notify the UI to refresh progress
            NotifyProgressChanged();
        }

    // Every achievement/stats file below an emulator folder, whatever its depth or extension.
        static List<string> FindAchievementFiles(string directory)
        {
            List<string> found = new List<string>();
            try
            {
                foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileName(file).ToLowerInvariant();
                    if (name.Contains("achievement") || name.Contains("stats")) found.Add(file);
                }
            }
            catch { }
            return found;
        }

    static void AttachWatcher(string directory, string filter, FileSystemEventHandler onChanged)
        {
            FileSystemWatcher watcher = new FileSystemWatcher(directory, filter)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.DirectoryName,
                IncludeSubdirectories = true
            };
            watcher.Changed += onChanged;
            watcher.Created += onChanged;
            watcher.Renamed += (s, e) => onChanged(s, e);
            activeWatchers.Add(watcher);
            watcher.EnableRaisingEvents = true;
        }

        static void LoadBaselineState(string appId, string filePath)
        {
            LoadBaselineState(appId, filePath, onlyKnownAchievements: false);
        }

        static void LoadBaselineState(string appId, string filePath, bool onlyKnownAchievements)
        {
            if (!File.Exists(filePath)) return;
            try
            {
                // Basic retry logic for file locks
                for (int i = 0; i < 3; i++)
                {
                    try
                    {
                        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        using var sr = new StreamReader(fs);
                        using JsonDocument doc = JsonDocument.Parse(sr.ReadToEnd());
                        foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
                        {
                            if (ExtractAchievementStatus(prop.Value) &&
                                (!onlyKnownAchievements || achievementNames.ContainsKey(appId + "_" + prop.Name)))
                            {
                                previousState[appId + "_" + prop.Name] = true;
                            }
                        }
                        break;
                    }
                    catch { Thread.Sleep(50); }
                }
            } catch { }
        }

        static void OnAchievementFileChanged(object sender, FileSystemEventArgs e, string appId)
        {
            OnAchievementFileChanged(sender, e, appId, onlyKnownAchievements: false);
        }

        static void OnAchievementFileChanged(object sender, FileSystemEventArgs e, string appId, bool onlyKnownAchievements)
        {
            Thread.Sleep(50); 
            try
            {
                using var fs = new FileStream(e.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                using JsonDocument doc = JsonDocument.Parse(sr.ReadToEnd());
                foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
                {
                    string achKey = prop.Name;
                    if (onlyKnownAchievements && !achievementNames.ContainsKey(appId + "_" + achKey)) continue;
                    bool isEarned = ExtractAchievementStatus(prop.Value);
                    string stateKey = appId + "_" + achKey; 

                    if (isEarned && TryMarkUnlocked(stateKey))
                    {
                        if (!AlertsSuppressed) TriggerUI(appId, achKey);
                    }
                    else if (!isEarned)
                    {
                        // Delete from memory so you can re-test it using Notepad!
                        previousState[stateKey] = false; 
                    }
                }
            } catch { }
        }

        static bool TryMarkUnlocked(string stateKey)
        {
            while (true)
            {
                if (previousState.TryAdd(stateKey, true)) return true;
                if (!previousState.TryGetValue(stateKey, out bool wasUnlocked)) continue;
                if (wasUnlocked) return false;
                if (previousState.TryUpdate(stateKey, true, false)) return true;
            }
        }

        static bool ExtractAchievementStatus(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("earned", out JsonElement earned)) return earned.GetBoolean(); 
            else if (element.ValueKind == JsonValueKind.True) return true; 
            return false;
        }

        static void ParseIniForBaseline(string appId, string filePath)
        {
            if (!File.Exists(filePath)) return;
            try
            {
                foreach (var entry in AchievementIni.ReadWithTimes(filePath))
                {
                    string stateKey = appId + "_" + entry.Key;
                    if (entry.Value.Unlocked)
                    {
                        previousState[stateKey] = true;
                        progressMilestones[stateKey] = 75;
                    }
                    else if (entry.Value.CurrentProgress.HasValue && entry.Value.MaximumProgress > 0)
                    {
                        progressMilestones[stateKey] = GetProgressMilestone(entry.Value.CurrentProgress.Value, entry.Value.MaximumProgress.Value);
                    }
                }
            }
            catch { }
        }

        static void ParseIniForChanges(string appId, string filePath)
        {
            Thread.Sleep(50);
            try
            {
                foreach (var entry in AchievementIni.ReadWithTimes(filePath))
                {
                    string stateKey = appId + "_" + entry.Key;
                    if (entry.Value.Unlocked)
                    {
                        progressMilestones[stateKey] = 75;
                        if (TryMarkUnlocked(stateKey))
                        {
                            if (!AlertsSuppressed) TriggerUI(appId, entry.Key);
                        }
                    }
                    else
                    {
                        if (entry.Value.CurrentProgress.HasValue && entry.Value.MaximumProgress > 0)
                            CheckProgressMilestone(appId, entry.Key, entry.Value);
                        // Forget it, so you can re-test by editing the file in Notepad.
                        previousState[stateKey] = false;
                    }
                }
            }
            catch { }
        }

        static int GetProgressMilestone(double current, double maximum)
        {
            if (maximum <= 0) return 0;
            double percentage = Math.Max(0, Math.Min(100, current / maximum * 100));
            return Math.Min(75, (int)(Math.Floor(percentage / 25) * 25));
        }

        static void CheckProgressMilestone(string appId, string achKey, AchievementState state)
        {
            double maximum = state.MaximumProgress!.Value;
            double current = Math.Max(0, Math.Min(maximum, state.CurrentProgress!.Value));
            int reached = GetProgressMilestone(current, maximum);
            string stateKey = appId + "_" + achKey;

            while (true)
            {
                if (!progressMilestones.TryGetValue(stateKey, out int previous))
                {
                    if (progressMilestones.TryAdd(stateKey, reached)) return;
                    continue;
                }

                if (reached == previous) return;
                if (reached < previous)
                {
                    if (progressMilestones.TryUpdate(stateKey, reached, previous)) return;
                    continue;
                }

                if (!progressMilestones.TryUpdate(stateKey, reached, previous)) continue;
                if (!AlertsSuppressed && IsProgressNotificationsEnabled(appId))
                    ShowProgressPopup(appId, achKey, current, maximum, reached);
                return;
            }
        }

        static bool IsProgressNotificationsEnabled(string appId)
        {
            try
            {
                TrackedGame? game = dashboard?.GetTrackedGames().FirstOrDefault(candidate => candidate.AppId == appId);
                return game?.ProgressNotifications ?? AppSettings.Current.ProgressNotifications;
            }
            catch (InvalidOperationException ex)
            {
                System.Diagnostics.Debug.WriteLine("Could not read per-game progress settings: " + ex.Message);
                return AppSettings.Current.ProgressNotifications;
            }
        }

        static void ShowProgressPopup(string appId, string achKey, double current, double maximum, int reached)
        {
            string lookupKey = appId + "_" + achKey;
            string name = achievementNames.TryGetValue(lookupKey, out string? displayName) ? displayName : achKey;
            string icon = achievementIcons.TryGetValue(lookupKey, out string? iconUrl) ? iconUrl : "";
            ShowPopup(new PopupData
            {
                Name = name,
                Icon = icon,
                Header = "Progress: " + reached + "%",
                RightText = current.ToString("0.##") + " / " + maximum.ToString("0.##"),
                Highlight = true,
                AppId = appId
            });
        }

        static void TriggerUI(string appId, string achKey)
        {
            string lookupKey = appId + "_" + achKey;
            string displayName = achievementNames.ContainsKey(lookupKey) ? achievementNames[lookupKey] : achKey;
            string iconUrl = achievementIcons.ContainsKey(lookupKey) ? achievementIcons[lookupKey] : "";
            double? percent = achievementRarity.TryGetValue(lookupKey, out double p) ? p : (double?)null;

            RecordUnlock(appId, achKey, displayName, percent);
            ShowPopup(displayName, iconUrl, percent, appId);
            CheckMilestones(appId);
            NotifyProgressChanged();
        }

        static string GetGameName(string appId)
        {
            try
            {
                TrackedGame? tracked = dashboard?.GetTrackedGames().FirstOrDefault(g => g.AppId == appId);
                if (tracked != null && tracked.Name.Length > 0) return tracked.Name;
            }
            catch { }
            return "App " + appId;
        }

        // Shows a special popup when this unlock takes a game past 25, 50, 75 or 100 percent of its achievements.
        static void CheckMilestones(string appId)
        {
            if (!AppSettings.Current.MilestonePopups) return;
            try
            {
                string prefix = appId + "_";
                int total = achievementNames.Keys.Count(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                if (total < 4) return;   // the names come from Steam; with so few achievements percentages mean little

                int unlocked = previousState.Count(entry => entry.Value && entry.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                unlocked = Math.Min(unlocked, total);
                if (unlocked <= 0) return;
                int before = unlocked - 1;

                // the highest milestone this single unlock crossed (integer maths, no rounding surprises)
                int reached = 0;
                foreach (int step in new[] { 25, 50, 75, 100 })
                {
                    if (unlocked * 100 >= step * total && before * 100 < step * total) reached = step;
                }
                if (reached == 0) return;

                string game = GetGameName(appId);
                bool completed = reached == 100;
                ShowPopup(new PopupData
                {
                    Name = completed ? "All achievements in " + game : game + ": " + reached + "% complete",
                    Header = completed ? "Game completed" : "Milestone reached",
                    RightText = unlocked + " of " + total,
                    Highlight = true,
                    CoverAppId = appId,
                    AppId = appId
                });
            }
            catch { }
        }

        // Saves the unlock to the history (and takes a screenshot if enabled) without slowing the popup down.
        static void RecordUnlock(string appId, string achKey, string displayName, double? percent)
        {
            string gameName = "App " + appId;
            try
            {
                TrackedGame? tracked = dashboard?.GetTrackedGames().FirstOrDefault(g => g.AppId == appId);
                if (tracked != null && tracked.Name.Length > 0) gameName = tracked.Name;
            }
            catch { }

            bool takeScreenshot = AppSettings.Current.ScreenshotOnUnlock;
            DateTime now = DateTime.UtcNow;
            Task.Run(() =>
            {
                string? screenshot = takeScreenshot ? ScreenshotService.Capture(gameName, displayName) : null;
                UnlockHistory.Add(new UnlockEntry
                {
                    TimeUtc = now,
                    AppId = appId,
                    GameName = gameName,
                    Key = achKey,
                    Name = displayName,
                    Percent = percent,
                    Screenshot = screenshot
                });
                BackupService.ScheduleAfterUnlock();
            });
        }

        // The folders where emulators keep per-game achievement files.
        public static List<(string Label, string Dir)> GetAchievementFolders(string appId, bool includeMissing = false)
        {
            List<(string Label, string Dir)> folders = new List<(string Label, string Dir)>();
            string goldberg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Goldberg SteamEmu Saves", appId);
            if (includeMissing || Directory.Exists(goldberg)) folders.Add(("Goldberg", goldberg));

            foreach (var emulator in EmulatorSources.IniDirs(appId))
            {
                if (includeMissing || Directory.Exists(emulator.Dir)) folders.Add((emulator.Label, emulator.Dir));
            }
            foreach (var empress in EmulatorSources.EmpressDirs(appId))
            {
                if (includeMissing || Directory.Exists(empress.Dir)) folders.Add((empress.Label, empress.Dir));
            }
            return folders;
        }

        public static List<(string Label, string Dir)> GetGseAchievementFolders()
        {
            string baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GSE Saves");
            if (!Directory.Exists(baseDir)) return new List<(string Label, string Dir)>();

            return Directory.GetDirectories(baseDir)
                .Where(dir => uint.TryParse(Path.GetFileName(dir), out _) &&
                              File.Exists(Path.Combine(dir, "achievements.json")))
                .Select(dir => ("GSE", dir))
                .ToList();
        }

        public static List<TrackedGame> GetTrackedGamesSnapshot()
        {
            try { return dashboard?.GetTrackedGames().ToList() ?? new List<TrackedGame>(); }
            catch { return new List<TrackedGame>(); }
        }

        static void LoadTranslator()
        {
            if (File.Exists(dictionaryPath)) {
                try {
                    string json = File.ReadAllText(dictionaryPath);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                        if (dict != null) foreach (var kvp in dict) achievementNames.TryAdd(kvp.Key, kvp.Value);
                    }
                } catch { }
            }

            if (File.Exists(iconsPath)) {
                try {
                    string json = File.ReadAllText(iconsPath);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                        if (dict != null) foreach (var kvp in dict) achievementIcons.TryAdd(kvp.Key, kvp.Value);
                    }
                } catch { }
            }

            if (File.Exists(rarityPath))
            {
                try
                {
                    var saved = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(rarityPath));
                    if (saved != null) foreach (var entry in saved) achievementRarity[entry.Key] = entry.Value;
                }
                catch { }
            }
        }

        public static void TriggerDataDownload(List<TrackedGame> games, string apiKey)
        {
            List<TrackedGame> snapshot = games.ToList();   // the list can change while we download
            Task.Run(() => DownloadAllGameData(snapshot, apiKey));
        }

        static async Task DownloadAllGameData(List<TrackedGame> games, string apiKey)
        {
            foreach (var game in games)
            {
                await FetchSteamData(game.AppId, apiKey);   // no key needed; the key is only a fallback
                await FetchRarity(game.AppId);              // public data, no key needed
            }

            try
            {
                if (games.Count > 0)
                {
                    foreach (var game in games) LoadGseAchievementBaselines(game.AppId);
                    File.WriteAllText(dictionaryPath, JsonSerializer.Serialize(achievementNames, new JsonSerializerOptions { WriteIndented = true }));
                    File.WriteAllText(iconsPath, JsonSerializer.Serialize(achievementIcons, new JsonSerializerOptions { WriteIndented = true }));
                }
                SaveRarity();
            }
            catch { }
            NotifyProgressChanged();
        }

        static void LoadGseAchievementBaselines(string appId)
        {
            string gseBaseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GSE Saves");
            if (!Directory.Exists(gseBaseDir)) return;

            foreach (string dir in Directory.GetDirectories(gseBaseDir))
            {
                string file = Path.Combine(dir, "achievements.json");
                if (File.Exists(file)) LoadBaselineState(appId, file, onlyKnownAchievements: true);
            }
        }

        // ---- RARITY: share of all Steam players who unlocked each achievement ----
        static async Task FetchRarity(string appId)
        {
            try
            {
                string url = $"https://api.steampowered.com/ISteamUserStats/GetGlobalAchievementPercentagesForApp/v2/?gameid={appId}";
                using (HttpResponseMessage response = await httpClient.GetAsync(url))
                {
                    if (!response.IsSuccessStatusCode) return;
                    using (JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
                    {
                        if (!doc.RootElement.TryGetProperty("achievementpercentages", out JsonElement container) ||
                            !container.TryGetProperty("achievements", out JsonElement list)) return;

                        foreach (JsonElement item in list.EnumerateArray())
                        {
                            string name = item.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "";
                            if (name.Length == 0 || !item.TryGetProperty("percent", out JsonElement p)) continue;

                            double percent = -1;
                            if (p.ValueKind == JsonValueKind.Number) percent = p.GetDouble();
                            else if (p.ValueKind == JsonValueKind.String &&
                                     double.TryParse(p.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsed)) percent = parsed;

                            if (percent >= 0) achievementRarity[appId + "_" + name] = percent;
                        }
                    }
                }
            }
            catch { }
        }

        static void SaveRarity()
        {
            File.WriteAllText(rarityPath, JsonSerializer.Serialize(achievementRarity.ToDictionary(e => e.Key, e => e.Value), new JsonSerializerOptions { WriteIndented = true }));
        }

        public static bool TryGetRarity(string appId, string achievementName, out double percent)
        {
            return achievementRarity.TryGetValue(appId + "_" + achievementName, out percent);
        }

        // Used by the details window: fetches the numbers once if this game isn't cached yet.
        public static async Task EnsureRarityAsync(string appId)
        {
            string prefix = appId + "_";
            if (achievementRarity.Keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) return;
            await FetchRarity(appId);
            try { SaveRarity(); } catch { }
        }

        static async Task FetchSteamData(string appId, string apiKey)
        {
            try
            {
                // Keyless first (also gives real descriptions for hidden achievements); the API key is only a fallback.
                string? json = await SteamSchema.TryFetchKeylessAsLegacyJsonAsync(httpClient, appId);
                if (json == null && !string.IsNullOrWhiteSpace(apiKey))
                {
                    string url = $"https://api.steampowered.com/ISteamUserStats/GetSchemaForGame/v2/?key={apiKey}&appid={appId}";
                    using HttpResponseMessage response = await httpClient.GetAsync(url);
                    if (response.IsSuccessStatusCode) json = await response.Content.ReadAsStringAsync();
                }
                if (json == null) return;

                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("game", out JsonElement gameElement) && gameElement.TryGetProperty("availableGameStats", out JsonElement statsElement) && statsElement.TryGetProperty("achievements", out JsonElement achievementsElement))
                {
                    foreach (JsonElement ach in achievementsElement.EnumerateArray())
                    {
                        string internalName = ach.GetProperty("name").GetString() ?? "";
                        string displayName = ach.GetProperty("displayName").GetString() ?? internalName;
                        string iconUrl = ach.TryGetProperty("icon", out JsonElement iconEl) ? iconEl.GetString() ?? "" : "";

                        achievementNames[$"{appId}_{internalName}"] = displayName;
                        achievementIcons[$"{appId}_{internalName}"] = iconUrl;
                    }
                }
            } catch { }
        }

        // ---- POPUPS ----
        // One worker thread shows popups one after another, so several unlocks at once
        // no longer pile up on top of each other (the old code started a new thread per popup).
        static readonly BlockingCollection<PopupData> popupQueue = new BlockingCollection<PopupData>();

        static void StartPopupWorker()
        {
            Thread worker = new Thread(() =>
            {
                foreach (var item in popupQueue.GetConsumingEnumerable())
                {
                    try
                    {
                        using OverlayWindow window = new OverlayWindow(item);
                        Application.Run(window);
                    }
                    catch { }
                }
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.IsBackground = true;
            worker.Name = "PopupWorker";
            worker.Start();
        }

        static void ShowPopup(PopupData data)
        {
            data.Icon = SteamStore.GetCommunityAssetUrl(data.Icon) ?? data.Icon;
            TrackedGame? trackedGame = null;
            if (!string.IsNullOrWhiteSpace(data.AppId))
            {
                try
                {
                    trackedGame = dashboard?.GetTrackedGames().FirstOrDefault(candidate => candidate.AppId == data.AppId);
                    if (trackedGame != null)
                    {
                        if (!string.IsNullOrWhiteSpace(trackedGame.NotificationPosition)) data.Position = trackedGame.NotificationPosition;
                        if (trackedGame.NotificationSeconds > 0) data.DurationSeconds = trackedGame.NotificationSeconds;
                        if (trackedGame.NotificationVolume.HasValue) data.SoundVolume = trackedGame.NotificationVolume.Value;
                        if (!string.IsNullOrWhiteSpace(trackedGame.NotificationStyle)) data.Style = trackedGame.NotificationStyle;
                    }
                }
                catch (InvalidOperationException ex)
                {
                    System.Diagnostics.Debug.WriteLine("Could not read per-game popup settings: " + ex.Message);
                }
            }
            AppSettings settings = AppSettings.Current;
            data.Style ??= settings.PopupStyle;
            if (settings.ObsOverlay) OverlayServer.Broadcast(data);   // browser source (OBS)
            if (settings.DesktopPopup) popupQueue.Add(data);          // on-screen popup
            if (settings.NativeWindowsNotifications) ShowWindowsNotification(data);
        }

        static void ShowWindowsNotification(PopupData data)
        {
            if (uiMarshal == null || uiMarshal.IsDisposed || trayIcon == null) return;

            Action show = () =>
            {
                if (trayIcon == null || !trayIcon.Visible) return;
                trayIcon.BalloonTipTitle = string.IsNullOrWhiteSpace(data.Header) ? "Achievement unlocked" : data.Header;
                trayIcon.BalloonTipText = data.Name;
                trayIcon.BalloonTipIcon = ToolTipIcon.Info;
                trayIcon.ShowBalloonTip(5000);
            };

            try
            {
                if (uiMarshal.InvokeRequired) uiMarshal.BeginInvoke(show);
                else show();
            }
            catch (InvalidOperationException ex)
            {
                System.Diagnostics.Trace.TraceError("Could not display Windows notification: " + ex.Message);
            }
        }

        static void ShowPopup(string achievementName, string iconUrl, double? percent = null, string? appId = null)
        {
            ShowPopup(new PopupData { Name = achievementName, Icon = iconUrl, Percent = percent, AppId = appId });
        }

        public static void ShowTestPopup(string? style = null) =>
            ShowPopup(new PopupData { Name = "Test Achievement", Percent = 1.8, Style = style });

        static void OpenUrl(string url)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.WriteError("open-update-url-failed", ex); }
        }

        static void StartAutoUpdateCheck()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(20000);
                    AppSettings settings = AppSettings.Current;
                    if (!settings.AutoUpdateCheck ||
                        DateTime.UtcNow - settings.LastUpdateCheckUtc < TimeSpan.FromHours(24)) return;

                    UpdateResult result = await UpdateChecker.CheckAsync();
                    if (!result.Ok) return;
                    settings.LastUpdateCheckUtc = DateTime.UtcNow;
                    AppSettings.Save();
                    if (!result.UpdateAvailable) return;

                    uiMarshal?.BeginInvoke(new Action(() =>
                    {
                        if (trayIcon == null) return;
                        pendingUpdateUrl = result.Url;
                        trayIcon.BalloonTipTitle = "Update available";
                        trayIcon.BalloonTipText = "Achievement Tracker " + result.LatestVersion + " is out. Click to open the download page.";
                        trayIcon.BalloonTipIcon = ToolTipIcon.Info;
                        trayIcon.ShowBalloonTip(8000);
                    }));
                }
                catch (Exception ex)
                {
                    AppLog.WriteError("update-check-failed", ex);
                }
            });
        }

        public static async void CheckForUpdatesNow()
        {
            UpdateResult result = await UpdateChecker.CheckAsync();
            if (result.Ok)
            {
                AppSettings.Current.LastUpdateCheckUtc = DateTime.UtcNow;
                AppSettings.Save();
            }

            if (!result.Ok)
            {
                MessageBox.Show("Could not reach GitHub to look for updates. Check your internet connection and try again.",
                    "Check for updates", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else if (result.UpdateAvailable)
            {
                DialogResult answer = MessageBox.Show(
                    "Version " + result.LatestVersion + " is available. You have " + UpdateChecker.CurrentText + ".\n\nOpen the download page?",
                    "Update available", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (answer == DialogResult.Yes) OpenUrl(result.Url);
            }
            else
            {
                MessageBox.Show("You are up to date (version " + UpdateChecker.CurrentText + ").",
                    "Check for updates", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        // Shown by SessionTracker when a game closes.
        public static void ShowSessionRecap(string appId, string game, string playTime, int unlocks) => ShowPopup(new PopupData
        {
            Name = game + ": " + playTime + " played",
            Header = "Session recap",
            RightText = unlocks == 0 ? "No unlocks" : unlocks == 1 ? "1 unlock" : unlocks + " unlocks",
            Highlight = unlocks > 0,
            CoverAppId = appId,
            AppId = appId
        });

        public static void ShowTestMilestone() => ShowPopup(new PopupData
        {
            Name = "Test Game: 50% complete",
            Header = "Milestone reached",
            RightText = "12 of 24",
            Highlight = true
        });

        // Starts or stops the local OBS overlay server according to the current settings.
        public static void ApplyOverlaySettings()
        {
            AppSettings settings = AppSettings.Current;
            if (settings.ObsOverlay)
            {
                if (!OverlayServer.IsRunning) OverlayServer.Start(settings.ObsPort);
            }
            else
            {
                OverlayServer.Stop();
            }
        }
    }
}
