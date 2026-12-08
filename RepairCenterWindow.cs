using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AchievementTracker
{
    /// <summary>
    /// One screen that runs the Game Health check for every tracked game and shows which ones need attention.
    /// Scanning never changes files. "Review selected" opens that game's Game Health window, where a repair
    /// from a backup (with a safety copy first) is offered.
    /// </summary>
    public sealed class RepairCenterWindow : Form
    {
        private sealed class Entry
        {
            public TrackedGame Game = null!;
            public int Errors;
            public int Warnings;
            public int Healthy;
            public string Detail = "";
        }

        private readonly MainWindow owner;
        private readonly RowListBox list;
        private readonly Label summary;
        private readonly FlatButton reviewButton;
        private readonly FlatButton rescanButton;
        private List<Entry> entries = new List<Entry>();
        private bool scanning;

        public RepairCenterWindow(MainWindow owner)
        {
            this.owner = owner;

            Text = "Repair center";
            ClientSize = new Size(760, 560);
            MinimumSize = new Size(640, 460);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Base;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            DoubleBuffered = true;
            Icon? appIcon = AppPaths.LoadIcon();
            if (appIcon != null) Icon = appIcon;
            Theme.StyleWindow(this);

            Label title = MakeLabel("Repair center", Theme.Title, Theme.Text, 24, 18);
            Label intro = MakeLabel("Checks the achievement files of every tracked game. Scanning never changes anything.", Theme.Small, Theme.Muted, 24, 54);
            summary = MakeLabel("Checking...", Theme.BodyStrong, Theme.Muted, 24, 84);

            list = new RowListBox { ItemHeight = 64, BackColor = Theme.Base };
            list.SetBounds(24, 116, 712, 340);
            list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            list.DrawItem += List_DrawItem;
            list.SelectedIndexChanged += (s, e) => UpdateReviewButton();
            list.MouseDoubleClick += (s, e) => ReviewSelected();

            Label hint = MakeLabel("Review opens the game's health check, where a damaged file can be restored from your newest valid backup.", Theme.Small, Theme.Muted, 24, 468);
            hint.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;

            reviewButton = new FlatButton { Text = "Review selected", Kind = ButtonKind.Primary, Enabled = false };
            reviewButton.SetBounds(340, 500, 170, 38);
            reviewButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            reviewButton.Click += (s, e) => ReviewSelected();

            rescanButton = new FlatButton { Text = "Rescan all", Kind = ButtonKind.Secondary };
            rescanButton.SetBounds(520, 500, 106, 38);
            rescanButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            rescanButton.Click += async (s, e) => await ScanAllAsync();

            FlatButton closeButton = new FlatButton { Text = "Close", Kind = ButtonKind.Secondary };
            closeButton.SetBounds(636, 500, 100, 38);
            closeButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            closeButton.Click += (s, e) => Close();

            Controls.Add(title);
            Controls.Add(intro);
            Controls.Add(summary);
            Controls.Add(list);
            Controls.Add(hint);
            Controls.Add(reviewButton);
            Controls.Add(rescanButton);
            Controls.Add(closeButton);

            Shown += async (s, e) => await ScanAllAsync();
        }

        private async Task ScanAllAsync()
        {
            if (scanning) return;
            scanning = true;
            rescanButton.Enabled = false;
            reviewButton.Enabled = false;

            List<TrackedGame> games = owner.GetTrackedGames().ToList();
            List<Entry> result = new List<Entry>();
            for (int i = 0; i < games.Count; i++)
            {
                summary.Text = "Checking " + (i + 1) + " of " + games.Count + "...";
                summary.ForeColor = Theme.Muted;
                TrackedGame game = games[i];
                Entry entry = await Task.Run(() => ScanOne(game));
                if (IsDisposed) return;
                result.Add(entry);
            }

            entries = result
                .OrderByDescending(x => x.Errors)
                .ThenBy(x => x.Game.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            list.BeginUpdate();
            list.Items.Clear();
            foreach (Entry entry in entries) list.Items.Add(entry);
            list.EndUpdate();
            list.Invalidate();

            UpdateSummary();
            scanning = false;
            rescanButton.Enabled = true;
            UpdateReviewButton();
        }

        private static Entry ScanOne(TrackedGame game)
        {
            Entry entry = new Entry { Game = game };
            try
            {
                // tracking checks (names, progress, watchers...) and the achievement file checks
                List<AchievementHealthItem> items = TrackingHealthService.ScanAll(game);
                entry.Errors = items.Count(i => i.Severity == AchievementHealthSeverity.Error);
                entry.Warnings = items.Count(i => i.Severity == AchievementHealthSeverity.Warning);
                // "Healthy" counts readable achievement files only, not the tracking checks
                entry.Healthy = items.Count(i => i.Severity == AchievementHealthSeverity.Healthy &&
                                                 !i.Source.StartsWith("Tracking", StringComparison.Ordinal));

                if (entry.Errors > 0)
                    entry.Detail = items.First(i => i.Severity == AchievementHealthSeverity.Error).Message;   // tracking problems come first
                else if (entry.Healthy > 0)
                    entry.Detail = entry.Healthy + (entry.Healthy == 1 ? " achievement file is readable." : " achievement files are readable.");
                else
                    entry.Detail = "No local achievement files found. This is normal if the game has not written any yet.";
            }
            catch (Exception ex)
            {
                entry.Errors = 1;
                entry.Detail = "Could not check this game: " + ex.Message;
            }
            return entry;
        }

        private void UpdateSummary()
        {
            int total = entries.Count;
            int problems = entries.Count(x => x.Errors > 0);
            int noData = entries.Count(x => x.Errors == 0 && x.Healthy == 0);

            if (total == 0)
            {
                summary.Text = "No games are tracked yet.";
                summary.ForeColor = Theme.Muted;
            }
            else if (problems > 0)
            {
                summary.Text = problems + (problems == 1 ? " of " : " of ") + total + (total == 1 ? " game needs attention." : " games need attention.");
                summary.ForeColor = Theme.Danger;
            }
            else
            {
                summary.Text = "No problems found in " + total + (total == 1 ? " game" : " games") +
                               (noData > 0 ? " (" + noData + " without local achievement files)." : ".");
                summary.ForeColor = Theme.Good;
            }
        }

        private void UpdateReviewButton()
        {
            reviewButton.Enabled = !scanning && list.SelectedItem is Entry;
        }

        private async void ReviewSelected()
        {
            if (scanning || list.SelectedItem is not Entry entry) return;
            using (GameHealthWindow window = new GameHealthWindow(owner, entry.Game))
                window.ShowDialog(this);
            await ScanAllAsync();   // a repair may have changed things
        }

        private void List_DrawItem(object? sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= list.Items.Count) return;
            if (list.Items[e.Index] is not Entry entry) return;

            Graphics g = e.Graphics;
            Theme.Smooth(g);
            bool selected = list.SelectedIndex == e.Index;
            bool hover = list.HoverIndex == e.Index;
            Rectangle r = new Rectangle(e.Bounds.X, e.Bounds.Y + 3, e.Bounds.Width - 2, e.Bounds.Height - 6);

            using (GraphicsPath path = Theme.RoundedRect(r, 12f))
            using (SolidBrush fill = new SolidBrush(selected ? Theme.Hover : hover ? Theme.Raised : Theme.Surface))
            using (Pen border = new Pen(selected ? Theme.Accent : Theme.Border))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }

            Color color = entry.Errors > 0 ? Theme.Danger : entry.Healthy > 0 ? Theme.Good : Theme.Accent;
            string status = entry.Errors > 0
                ? (entry.Errors == 1 ? "1 issue" : entry.Errors + " issues")
                : entry.Healthy > 0 ? "Healthy" : "No local data";

            Theme.DrawText(g, entry.Game.Name, Theme.BodyStrong, Theme.Text,
                new Rectangle(r.X + 16, r.Y + 8, Math.Max(10, r.Width - 190), 22));
            Theme.DrawText(g, entry.Detail, Theme.Small, Theme.Muted,
                new Rectangle(r.X + 16, r.Y + 32, Math.Max(10, r.Width - 190), 18));
            Theme.DrawText(g, status, Theme.BodyStrong, color,
                new Rectangle(r.Right - 160, r.Y, 144, r.Height), TextFormatFlags.Right);
        }

        private static Label MakeLabel(string text, Font font, Color color, int x, int y)
        {
            return new Label
            {
                Text = text,
                Font = font,
                ForeColor = color,
                BackColor = Theme.Base,
                AutoSize = true,
                Location = new Point(x, y)
            };
        }
    }
}
