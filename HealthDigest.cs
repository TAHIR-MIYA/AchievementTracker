using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AchievementTracker
{
    /// <summary>
    /// Remembers which games currently have a tracking or file problem, so the Library can show a small
    /// red mark on their tiles. It runs the Game Health scan quietly in the background, one game at a time,
    /// and never more than once every few seconds. Scanning does not change any file.
    /// </summary>
    public static class HealthDigest
    {
        private const int DelayMilliseconds = 4000;   // wait for bursts (several unlocks, a download) to settle

        private static readonly ConcurrentDictionary<string, bool> problems = new ConcurrentDictionary<string, bool>();
        private static Func<List<TrackedGame>>? provider;
        private static int scheduled;
        private static int running;

        public static event EventHandler? Changed;

        public static void Start(Func<List<TrackedGame>> gameProvider)
        {
            provider = gameProvider;
            Request();
        }

        public static bool HasProblem(string appId) => problems.TryGetValue(appId, out bool bad) && bad;

        /// <summary>Asks for a fresh scan soon. Many requests in a row become one scan.</summary>
        public static void Request()
        {
            if (provider == null) return;
            if (Interlocked.Exchange(ref scheduled, 1) == 1) return;   // one is already waiting
            _ = Task.Run(async () =>
            {
                await Task.Delay(DelayMilliseconds);
                Interlocked.Exchange(ref scheduled, 0);
                await ScanAsync();
            });
        }

        private static async Task ScanAsync()
        {
            if (Interlocked.Exchange(ref running, 1) == 1) { Request(); return; }   // run again after the current scan
            try
            {
                List<TrackedGame> games;
                try
                {
                    games = provider?.Invoke().ToList() ?? new List<TrackedGame>();
                }
                catch (InvalidOperationException)
                {
                    return;   // the game list was being changed at that moment; the next request tries again
                }
                HashSet<string> ids = new HashSet<string>(games.Select(g => g.AppId));
                foreach (string stale in problems.Keys.Where(k => !ids.Contains(k)).ToList())
                    problems.TryRemove(stale, out _);

                bool changed = false;
                foreach (TrackedGame game in games)
                {
                    bool bad;
                    try
                    {
                        bad = await Task.Run(() => TrackingHealthService.ScanAll(game)
                            .Any(item => item.Severity == AchievementHealthSeverity.Error));
                    }
                    catch
                    {
                        continue;   // a scan that fails is not shown as a problem
                    }
                    bool before = HasProblem(game.AppId);
                    problems[game.AppId] = bad;
                    if (before != bad) changed = true;
                }
                if (changed) Changed?.Invoke(null, EventArgs.Empty);
            }
            finally
            {
                Interlocked.Exchange(ref running, 0);
            }
        }
    }
}
