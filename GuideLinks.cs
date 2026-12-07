using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace AchievementTracker
{
    /// <summary>
    /// Links to places that help with a game's achievements: Steam's own pages, community guides and a web search.
    /// The app only opens these in your browser; nothing is downloaded.
    /// </summary>
    public static class GuideLinks
    {
        private static bool IsAppId(string appId) => uint.TryParse(appId, out _);

        public static string SteamGuides(string appId) => "https://steamcommunity.com/app/" + appId + "/guides/";

        public static string SteamGuideSearch(string appId, string text) =>
            SteamGuides(appId) + "?searchText=" + Uri.EscapeDataString(text);

        public static string SteamAchievements(string appId) => "https://steamcommunity.com/stats/" + appId + "/achievements/";

        public static string SteamHunters(string appId) => "https://steamhunters.com/apps/" + appId + "/achievements";

        public static string WebSearch(string query) => "https://www.google.com/search?q=" + Uri.EscapeDataString(query);

        /// <summary>Opens a link in the default browser. Only https links are allowed.</summary>
        public static void Open(string url)
        {
            try
            {
                if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        // ---------------------------------------------------------------- menus

        public static ContextMenuStrip CreateMenu()
        {
            return new ContextMenuStrip
            {
                ShowImageMargin = false,
                Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors()) { RoundedEdges = false },
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                Font = Theme.Body
            };
        }

        /// <summary>Game-wide links (the Guides button in the achievements window).</summary>
        public static void FillGameMenu(ContextMenuStrip menu, TrackedGame game)
        {
            menu.Items.Clear();
            if (IsAppId(game.AppId))
            {
                menu.Items.Add("Steam Community guides", null, (s, e) => Open(SteamGuides(game.AppId)));
                menu.Items.Add("Steam achievements page", null, (s, e) => Open(SteamAchievements(game.AppId)));
                menu.Items.Add("SteamHunters (difficulty and rarity)", null, (s, e) => Open(SteamHunters(game.AppId)));
            }
            menu.Items.Add("Search: 100% achievement guide", null,
                (s, e) => Open(WebSearch(game.Name + " 100% achievement guide")));
        }

        /// <summary>Links for one achievement (right-click in the list).</summary>
        public static void FillAchievementMenu(ContextMenuStrip menu, TrackedGame game, string achievementName)
        {
            menu.Items.Clear();
            string query = game.Name + " " + achievementName + " achievement guide";
            menu.Items.Add("Find a guide for this achievement", null, (s, e) => Open(WebSearch(query)));
            if (IsAppId(game.AppId))
                menu.Items.Add("Search Steam Community guides", null, (s, e) => Open(SteamGuideSearch(game.AppId, achievementName)));
            menu.Items.Add("Copy achievement name", null, (s, e) =>
            {
                try { Clipboard.SetText(achievementName); } catch { }
            });
        }

        private sealed class DarkMenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Theme.Surface;
            public override Color ImageMarginGradientBegin => Theme.Surface;
            public override Color ImageMarginGradientMiddle => Theme.Surface;
            public override Color ImageMarginGradientEnd => Theme.Surface;
            public override Color MenuItemSelected => Theme.Hover;
            public override Color MenuItemSelectedGradientBegin => Theme.Hover;
            public override Color MenuItemSelectedGradientEnd => Theme.Hover;
            public override Color MenuItemBorder => Theme.Hover;
            public override Color MenuBorder => Theme.Border;
            public override Color SeparatorDark => Theme.Border;
            public override Color SeparatorLight => Theme.Border;
        }
    }
}
