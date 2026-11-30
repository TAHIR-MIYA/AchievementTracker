using System;
using System.Drawing;
using System.IO;
using System.Reflection;

namespace AchievementTracker
{
    /// <summary>
    /// Resolves bundled assets and per-user data independently of the current working directory.
    /// </summary>
    public static class AppPaths
    {
        private static readonly object AssetGate = new object();
        private const string AssetResourcePrefix = "AchievementTracker.Assets.";

        public static string InBase(string fileName) => Path.Combine(AppContext.BaseDirectory, fileName);

        public static string UserDataDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AchievementTracker");

        /// <summary>Gets a writable per-user file path, migrating an existing file beside the exe on first use.</summary>
        public static string UserDataFile(string fileName)
        {
            if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
                throw new ArgumentException("Only a file name can be used for per-user data.", nameof(fileName));

            Directory.CreateDirectory(UserDataDirectory);
            string destination = Path.Combine(UserDataDirectory, fileName);
            if (File.Exists(destination)) return destination;

            string legacy = InBase(fileName);
            if (File.Exists(legacy) &&
                !string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.Copy(legacy, destination);
                }
                catch (IOException) when (File.Exists(destination))
                {
                    // A concurrent startup already completed this one-time migration.
                }
            }

            return destination;
        }

        /// <summary>Finds an override beside the exe or current directory, then extracts a bundled asset if present.</summary>
        public static string? FindAsset(string fileName)
        {
            string a = InBase(fileName);
            if (File.Exists(a)) return a;
            string b = Path.Combine(Environment.CurrentDirectory, fileName);
            if (File.Exists(b)) return b;

            Assembly assembly = typeof(AppPaths).Assembly;
            using Stream? resource = assembly.GetManifestResourceStream(AssetResourcePrefix + fileName);
            if (resource == null) return null;

            string version = assembly.GetName().Version?.ToString() ?? "0";
            string directory = Path.Combine(UserDataDirectory, "assets", version);
            string destination = Path.Combine(directory, fileName);
            lock (AssetGate)
            {
                if (!File.Exists(destination))
                {
                    Directory.CreateDirectory(directory);
                    using FileStream output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
                    resource.CopyTo(output);
                }
            }

            return destination;
        }

        /// <summary>
        /// The app icon. Uses app_icon.ico if it is next to the exe; otherwise reads the icon that is
        /// embedded in the .exe itself, so the icon still shows even if the .ico file is missing.
        /// </summary>
        public static Icon? LoadIcon()
        {
            try
            {
                string? file = FindAsset("app_icon.ico");
                if (file != null) return new Icon(file);
            }
            catch { }

            try
            {
                string? exe = Environment.ProcessPath;
                if (exe != null) return Icon.ExtractAssociatedIcon(exe);
            }
            catch { }
            return null;
        }
    }
}
