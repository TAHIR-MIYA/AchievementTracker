using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;

namespace AchievementTracker
{
    public static class AppLog
    {
        private const long MaximumLogBytes = 1024 * 1024;
        private static readonly object Gate = new object();
        private static bool initialized;
        private static string? lastErrorType;

        public static string LogPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AchievementTracker", "logs", "tracker.log");

        public static string PreviousLogPath => LogPath + ".1";
        public static bool IsAvailable { get; private set; }
        public static string LastErrorType => lastErrorType ?? "none";

        public static void Initialize()
        {
            lock (Gate)
            {
                if (initialized) return;
                initialized = true;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                    RotateIfNeeded();
                    IsAvailable = true;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
                {
                    lastErrorType = ex.GetType().Name;
                }
            }
            WriteInfo("application-started");
        }

        public static void WriteInfo(string eventName) => Write("INFO", eventName);

        public static void WriteError(string eventName, Exception exception)
        {
            Write("ERROR", eventName + "-" + exception.GetType().Name);
        }

        private static void Write(string level, string eventName)
        {
            if (!IsAvailable) return;
            string safeEvent = new string(eventName
                .Where(character => char.IsLetterOrDigit(character) || character == '-' || character == '_')
                .Take(100)
                .ToArray());
            string line = DateTime.UtcNow.ToString("O") + " " + level + " " + safeEvent + Environment.NewLine;

            lock (Gate)
            {
                try
                {
                    RotateIfNeeded();
                    File.AppendAllText(LogPath, line, new UTF8Encoding(false));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
                {
                    lastErrorType = ex.GetType().Name;
                    IsAvailable = false;
                }
            }
        }

        private static void RotateIfNeeded()
        {
            if (!File.Exists(LogPath) || new FileInfo(LogPath).Length < MaximumLogBytes) return;
            if (File.Exists(PreviousLogPath)) File.Delete(PreviousLogPath);
            File.Move(LogPath, PreviousLogPath);
        }
    }
}
