using System;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace AchievementTracker
{
    public class UpdateResult
    {
        public bool Ok { get; set; }
        public bool UpdateAvailable { get; set; }
        public string LatestVersion { get; set; } = "";
        public string Url { get; set; } = "";
    }

    public static class UpdateChecker
    {
        public const string ReleasesPage = "https://github.com/TAHIR-MIYA/AchievementTracker/releases/latest";
        private const string Api = "https://api.github.com/repos/TAHIR-MIYA/AchievementTracker/releases/latest";
        private const string AllowedUrlStart = "https://github.com/TAHIR-MIYA/AchievementTracker/";

        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("AchievementTracker-UpdateCheck");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }

        public static Version Current
        {
            get
            {
                Version? version = Assembly.GetExecutingAssembly().GetName().Version;
                return version == null ? new Version(1, 0, 0) : new Version(version.Major, version.Minor, Math.Max(0, version.Build));
            }
        }

        public static string CurrentText => Current.ToString(3);

        public static async Task<UpdateResult> CheckAsync()
        {
            try
            {
                using HttpResponseMessage response = await Http.GetAsync(Api);
                if (!response.IsSuccessStatusCode) return new UpdateResult();

                using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                string tag = doc.RootElement.TryGetProperty("tag_name", out JsonElement tagElement)
                    ? tagElement.GetString() ?? ""
                    : "";
                string url = doc.RootElement.TryGetProperty("html_url", out JsonElement urlElement)
                    ? urlElement.GetString() ?? ""
                    : "";

                if (!TryParseVersion(tag, out Version latest)) return new UpdateResult();
                if (!url.StartsWith(AllowedUrlStart, StringComparison.OrdinalIgnoreCase)) url = ReleasesPage;

                return new UpdateResult
                {
                    Ok = true,
                    UpdateAvailable = latest > Current,
                    LatestVersion = latest.ToString(3),
                    Url = url
                };
            }
            catch
            {
                return new UpdateResult();
            }
        }

        private static bool TryParseVersion(string tag, out Version version)
        {
            string text = tag.Trim().TrimStart('v', 'V');
            int suffix = text.IndexOfAny(new[] { '-', '+', ' ' });
            if (suffix >= 0) text = text.Substring(0, suffix);
            if (Version.TryParse(text, out Version? parsed) && parsed != null)
            {
                version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build));
                return true;
            }
            version = new Version(0, 0, 0);
            return false;
        }
    }
}
