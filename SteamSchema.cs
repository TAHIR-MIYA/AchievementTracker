using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace AchievementTracker
{
    /// <summary>
    /// Loads a game's achievement list from Steam without an API key
    /// (IPlayerService/GetGameAchievements). The answer is converted to the same JSON shape that the
    /// older key-based GetSchemaForGame call returns, so the rest of the app can read both the same way.
    /// Unlike the old call, this one also gives real descriptions for hidden achievements.
    /// </summary>
    public static class SteamSchema
    {
        const string IconBase = "https://steamcdn-a.akamaihd.net/steamcommunity/public/images/apps/";

        /// <summary>Returns the list as legacy-shaped JSON, or null if Steam did not give a usable answer.</summary>
        public static async Task<string?> TryFetchKeylessAsLegacyJsonAsync(HttpClient client, string appId)
        {
            try
            {
                if (!uint.TryParse(appId, out _)) return null;
                string url = $"https://api.steampowered.com/IPlayerService/GetGameAchievements/v1/?appid={appId}&language=english";
                using HttpResponseMessage response = await client.GetAsync(url);
                if (!response.IsSuccessStatusCode) return null;

                using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                if (!doc.RootElement.TryGetProperty("response", out JsonElement body) ||
                    !body.TryGetProperty("achievements", out JsonElement list) ||
                    list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0) return null;

                using var stream = new MemoryStream();
                using (var w = new Utf8JsonWriter(stream))
                {
                    w.WriteStartObject();
                    w.WriteStartObject("game");
                    w.WriteStartObject("availableGameStats");
                    w.WriteStartArray("achievements");
                    foreach (JsonElement a in list.EnumerateArray())
                    {
                        string name = Str(a, "internal_name");
                        if (name.Length == 0) continue;
                        w.WriteStartObject();
                        w.WriteString("name", name);
                        w.WriteString("displayName", Str(a, "localized_name", name));
                        w.WriteString("description", Str(a, "localized_desc"));
                        bool hidden = a.TryGetProperty("hidden", out JsonElement h) &&
                                      (h.ValueKind == JsonValueKind.True || (h.ValueKind == JsonValueKind.Number && h.GetInt32() == 1));
                        w.WriteNumber("hidden", hidden ? 1 : 0);
                        string icon = Str(a, "icon");
                        string gray = Str(a, "icon_gray");
                        w.WriteString("icon", icon.Length > 0 ? IconBase + appId + "/" + icon : "");
                        w.WriteString("icongray", gray.Length > 0 ? IconBase + appId + "/" + gray : "");
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                    w.WriteEndObject();
                    w.WriteEndObject();
                }
                return Encoding.UTF8.GetString(stream.ToArray());
            }
            catch
            {
                return null;   // offline, blocked or an unexpected answer: the caller falls back
            }
        }

        static string Str(JsonElement element, string property, string fallback = "")
        {
            return element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? fallback
                : fallback;
        }
    }
}
