using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AchievementTracker
{
    /// <summary>Lists games found by SmartFind, with their names from Steam, and adds the ticked ones.</summary>
    public class SmartFindWindow : Form
    {
        private readonly MainWindow owner;
        private readonly List<(FoundGame Game, CheckBox Box, string Name)> rows = new List<(FoundGame, CheckBox, string)>();
        private readonly Label status;
        private readonly FlowLayoutPanel list;
        private readonly FlatButton addButton;
        private readonly Dictionary<string, string> names = new Dictionary<string, string>();

        public SmartFindWindow(MainWindow owner)
        {
            this.owner = owner;

            Text = "Smart Find";
            ClientSize = new Size(640, 560);
            MinimumSize = new Size(520, 440);
            BackColor = Theme.Base;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterParent;
            DoubleBuffered = true;
            Icon? appIcon = AppPaths.LoadIcon();
            if (appIcon != null) Icon = appIcon;
            Theme.StyleWindow(this);

            Panel bottom = new Panel { Dock = DockStyle.Bottom, Height = 70, BackColor = Theme.Base };
            addButton = new FlatButton { Text = "Add selected", Kind = ButtonKind.Primary, Enabled = false };
            FlatButton closeButton = new FlatButton { Text = "Close", Kind = ButtonKind.Secondary };
            closeButton.Click += (s, e) => Close();
            addButton.Click += (s, e) => AddSelected();
            bottom.Controls.Add(addButton);
            bottom.Controls.Add(closeButton);
            bottom.Resize += (s, e) =>
            {
                closeButton.SetBounds(bottom.Width - 20 - 110, 16, 110, 38);
                addButton.SetBounds(bottom.Width - 20 - 110 - 10 - 150, 16, 150, 38);
            };

            Panel top = new Panel { Dock = DockStyle.Top, Height = 104, BackColor = Theme.Base };
            Label title = new Label { Text = "Smart Find", Font = Theme.HeadFont(18f), ForeColor = Theme.Text, BackColor = Theme.Base, AutoSize = true, Location = new Point(24, 18) };
            Label hint = new Label
            {
                Text = "Games that already have achievement files on this PC (CODEX, RUNE, CPY, FLT, TENOKE, OnlineFix, Goldberg, GSE) but are not tracked yet. Only folder and file names are read.",
                Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Theme.Base, Location = new Point(24, 52), Size = new Size(580, 40)
            };
            top.Controls.Add(title);
            top.Controls.Add(hint);
            top.Resize += (s, e) => hint.Width = Math.Max(100, top.Width - 48);

            status = new Label { Text = "Scanning...", Font = Theme.Body, ForeColor = Theme.Muted, BackColor = Theme.Base, Dock = DockStyle.Top, Height = 30, Padding = new Padding(24, 4, 0, 0) };

            list = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Theme.Surface,
                Padding = new Padding(16, 8, 8, 8)
            };

            Controls.Add(list);
            Controls.Add(status);
            Controls.Add(top);
            Controls.Add(bottom);

            Shown += async (s, e) => await ScanAsync();
        }

        private async Task ScanAsync()
        {
            List<string> trackedIds = owner.GetTrackedGames().Select(g => g.AppId).ToList();
            List<FoundGame> found = await Task.Run(() => SmartFind.Scan(trackedIds));
            if (IsDisposed) return;

            if (found.Count == 0)
            {
                status.Text = "No new games found. Everything with achievement files here is already tracked.";
                return;
            }

            status.Text = found.Count + (found.Count == 1 ? " game found. Tick the ones to add." : " games found. Tick the ones to add.");
            foreach (FoundGame game in found)
            {
                CheckBox box = new CheckBox
                {
                    Text = "App " + game.AppId + "   ·   " + game.Source,
                    Checked = true,
                    AutoSize = true,
                    Font = Theme.Body,
                    ForeColor = Theme.Text,
                    BackColor = Theme.Surface,
                    FlatStyle = FlatStyle.Flat,
                    Margin = new Padding(0, 4, 0, 4)
                };
                box.CheckedChanged += (s, e) => UpdateAddButton();
                list.Controls.Add(box);
                rows.Add((game, box, ""));
            }
            UpdateAddButton();

            // Names come from Steam one at a time, so the list fills in while you read it.
            for (int i = 0; i < rows.Count; i++)
            {
                FoundGame game = rows[i].Game;
                CheckBox box = rows[i].Box;
                LookupResult result = await SteamStore.LookupAsync(game.AppId);
                if (IsDisposed) return;
                if (result.Status == LookupStatus.Found)
                {
                    names[game.AppId] = result.Name;
                    box.Text = result.Name + "   ·   App " + game.AppId + "   ·   " + game.Source;
                }
                else if (result.Status == LookupStatus.NotFound)
                {
                    box.Checked = false;   // Steam does not know it: leave it for the user to decide
                    box.Text = "Unknown on Steam   ·   App " + game.AppId + "   ·   " + game.Source;
                }
            }
        }

        private void UpdateAddButton()
        {
            int count = rows.Count(r => r.Box.Checked);
            addButton.Enabled = count > 0;
            addButton.Text = count > 0 ? "Add " + count + (count == 1 ? " game" : " games") : "Add selected";
        }

        private void AddSelected()
        {
            List<(string Name, string AppId)> chosen = rows
                .Where(r => r.Box.Checked)
                .Select(r => (names.TryGetValue(r.Game.AppId, out string? n) ? n : "App " + r.Game.AppId, r.Game.AppId))
                .ToList();
            if (chosen.Count == 0) return;
            owner.AddFoundGames(chosen);
            Close();
        }
    }
}
