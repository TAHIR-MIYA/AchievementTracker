using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AchievementTracker
{
    public class PlaySession
    {
        public string AppId { get; set; } = "";
        public string GameName { get; set; } = "";
        public DateTime StartUtc { get; set; }
        public DateTime EndUtc { get; set; }
        public int Seconds { get; set; }
        public int Unlocks { get; set; }
    }

    /// <summary>
    /// Notices when a tracked game starts and stops, keeps play time, shows a recap popup and
    /// (optionally) makes a backup when the game closes. Sessions are saved in
    /// %APPDATA%\AchievementTracker\play_sessions.json (the newest 1000 are kept).
    ///
    /// A running program is matched to a tracked game in this order:
    ///   1. the game's install folder, when known (Detect from .exe);
    ///   2. a steam_appid.txt next to the program (or up to 3 folders above it) holding the App ID;
    ///   3. a folder in the program's path whose name equals the game's name.
    /// </summary>
    public static class SessionTracker
    {
        private const int PollMilliseconds = 5000;
        private const int MissesBeforeEnd = 3;      // the game must be gone for about 15 seconds
        private const int MinimumSeconds = 60;      // shorter runs (launcher checks, crashes) are ignored
        private const int MaxSessions = 1000;

        private sealed class ActiveSession
        {
            public DateTime StartUtc;
            public DateTime LastSeenUtc;
            public int Misses;
            public string GameName = "";
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, ActiveSession> active = new Dictionary<string, ActiveSession>();
        private static readonly Dictionary<int, string?> processCache = new Dictionary<int, string?>();   // process id -> App ID (or null)
        private static List<PlaySession> sessions = Load();
        private static Dictionary<string, int> totals = BuildTotals();
        private static System.Threading.Timer? timer;
        private static int polling;

        public static event EventHandler? Changed;

        public static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AchievementTracker", "play_sessions.json");

        public static void Start()
        {
            if (timer != null) return;
            timer = new System.Threading.Timer(_ => Poll(), null, 8000, PollMilliseconds);
        }

        /// <summary>Called when the app exits: saves any session still running, without popups or backups.</summary>
        public static void Stop()
        {
            timer?.Dispose();
            timer = null;
            List<string> ids;
            lock (Gate) ids = active.Keys.ToList();
            foreach (string id in ids) End(id, silent: true);
        }

        /// <summary>Total play time of a game in seconds (0 if never seen running).</summary>
        public static int TotalSeconds(string appId)
        {
            lock (Gate) return totals.TryGetValue(appId, out int seconds) ? seconds : 0;
        }

        public static string FormatPlayTime(int seconds)
        {
            if (seconds < 60) return "under a minute";
            int hours = seconds / 3600;
            int minutes = (seconds % 3600) / 60;
            if (hours == 0) return minutes + "m";
            return minutes == 0 ? hours + "h" : hours + "h " + minutes + "m";
        }

        // ------------------------------------------------------------ detection

        private static void Poll()
        {
            if (Interlocked.Exchange(ref polling, 1) == 1) return;   // the last poll is still running
            try
            {
                List<TrackedGame> games = Program.GetTrackedGamesSnapshot();
                HashSet<string> running = FindRunningGames(games);
                Dictionary<string, string> names = games
                    .Where(g => g.AppId.Length > 0)
                    .GroupBy(g => g.AppId)
                    .ToDictionary(g => g.Key, g => g.First().Name);

                List<string> finished = new List<string>();
                lock (Gate)
                {
                    DateTime now = DateTime.UtcNow;
                    foreach (string appId in running)
                    {
                        if (!active.TryGetValue(appId, out ActiveSession? session))
                        {
                            active[appId] = new ActiveSession
                            {
                                StartUtc = now,
                                LastSeenUtc = now,
                                GameName = names.TryGetValue(appId, out string? n) ? n : "App " + appId
                            };
                        }
                        else
                        {
                            session.LastSeenUtc = now;
                            session.Misses = 0;
                        }
                    }
                    foreach (var pair in active)
                    {
                        if (running.Contains(pair.Key)) continue;
                        pair.Value.Misses++;
                        if (pair.Value.Misses >= MissesBeforeEnd) finished.Add(pair.Key);
                    }
                }
                foreach (string appId in finished) End(appId, silent: false);
            }
            catch (Exception ex)
            {
                AppLog.WriteError("session-poll-failed", ex);
            }
            finally
            {
                Interlocked.Exchange(ref polling, 0);
            }
        }

        private static HashSet<string> FindRunningGames(List<TrackedGame> games)
        {
            HashSet<string> found = new HashSet<string>();
            if (games.Count == 0) return found;

            string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Process[] processes = Process.GetProcesses();
            HashSet<int> alive = new HashSet<int>();
            try
            {
                foreach (Process process in processes)
                {
                    int pid = process.Id;
                    alive.Add(pid);

                    string? appId;
                    if (!processCache.TryGetValue(pid, out appId))
                    {
                        appId = null;
                        string? path = QueryImagePath(pid);
                        if (!string.IsNullOrEmpty(path) &&
                            !path.StartsWith(windowsDir, StringComparison.OrdinalIgnoreCase))
                        {
                            appId = MatchGame(path, games);
                        }
                        processCache[pid] = appId;
                    }
                    if (appId != null) found.Add(appId);
                }
            }
            finally
            {
                foreach (Process process in processes) process.Dispose();
            }

            foreach (int pid in processCache.Keys.Where(pid => !alive.Contains(pid)).ToList())
                processCache.Remove(pid);
            return found;
        }

        private static string? MatchGame(string exePath, List<TrackedGame> games)
        {
            // 1. the install folder, when it is known
            foreach (TrackedGame game in games)
            {
                if (game.AppId.Length == 0 || string.IsNullOrWhiteSpace(game.InstallDir)) continue;
                string dir = game.InstallDir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                if (exePath.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return game.AppId;
            }

            // 2. steam_appid.txt next to the program or up to three folders above it
            try
            {
                string? folder = Path.GetDirectoryName(exePath);
                for (int level = 0; level < 4 && !string.IsNullOrEmpty(folder); level++)
                {
                    string file = Path.Combine(folder, "steam_appid.txt");
                    if (File.Exists(file))
                    {
                        string id = File.ReadAllText(file).Trim();
                        if (games.Any(g => g.AppId == id)) return id;
                    }
                    folder = Path.GetDirectoryName(folder);
                }
            }
            catch { }

            // 3. a folder in the path that is named like the game
            string[] parts = exePath.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 1; i < parts.Length - 1; i++)
            {
                string folderName = Normalize(parts[i]);
                if (folderName.Length < 4) continue;
                foreach (TrackedGame game in games)
                {
                    if (game.AppId.Length > 0 && Normalize(game.Name) == folderName) return game.AppId;
                }
            }
            return null;
        }

        private static string Normalize(string text)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in text)
            {
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        // Reads a program's path without needing admin rights (Process.MainModule fails for many processes).
        private const uint ProcessQueryLimitedInformation = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

        private static string? QueryImagePath(int pid)
        {
            IntPtr handle = IntPtr.Zero;
            try
            {
                handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
                if (handle == IntPtr.Zero) return null;
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (handle != IntPtr.Zero) CloseHandle(handle);
            }
        }

        // ------------------------------------------------------------ ending a session

        private static void End(string appId, bool silent)
        {
            ActiveSession? session;
            lock (Gate)
            {
                if (!active.TryGetValue(appId, out session)) return;
                active.Remove(appId);
            }

            int seconds = (int)(session.LastSeenUtc - session.StartUtc).TotalSeconds;
            if (seconds < MinimumSeconds) return;

            int unlocks = UnlockHistory.Snapshot().Count(e => e.AppId == appId && e.TimeUtc >= session.StartUtc);
            PlaySession finished = new PlaySession
            {
                AppId = appId,
                GameName = session.GameName,
                StartUtc = session.StartUtc,
                EndUtc = session.LastSeenUtc,
                Seconds = seconds,
                Unlocks = unlocks
            };

            lock (Gate)
            {
                sessions.Add(finished);
                if (sessions.Count > MaxSessions) sessions = sessions.Skip(sessions.Count - MaxSessions).ToList();
                totals = BuildTotals();
                Save();
            }
            AppLog.WriteInfo("session-ended");
            Changed?.Invoke(null, EventArgs.Empty);

            if (silent) return;

            AppSettings settings = AppSettings.Current;
            if (settings.SessionRecap)
                Program.ShowSessionRecap(appId, session.GameName, FormatPlayTime(seconds), unlocks);

            if (settings.BackupWhenGameCloses && settings.AutoBackup && !string.IsNullOrWhiteSpace(settings.BackupFolder))
                Task.Run(() => BackupService.RunNow(Program.GetTrackedGamesSnapshot()));
        }

        // ------------------------------------------------------------ storage

        private static List<PlaySession> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<List<PlaySession>>(File.ReadAllText(FilePath)) ?? new List<PlaySession>();
            }
            catch { }
            return new List<PlaySession>();
        }

        private static Dictionary<string, int> BuildTotals()
        {
            return sessions.GroupBy(s => s.AppId).ToDictionary(g => g.Key, g => g.Sum(s => s.Seconds));
        }

        private static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(sessions, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }
    }
}
