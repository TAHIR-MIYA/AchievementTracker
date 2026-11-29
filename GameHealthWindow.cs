using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace AchievementTracker
{
    public sealed class GameHealthWindow : Form
    {
        private readonly MainWindow owner;
        private readonly TrackedGame game;
        private readonly ListBox fileList;
        private readonly Label summary;
        private readonly FlatButton restoreButton;
        private List<AchievementHealthItem> items = new List<AchievementHealthItem>();

        public GameHealthWindow(MainWindow owner, TrackedGame game)
        {
            this.owner = owner;
            this.game = game;

            Text = game.Name + " - Game Health";
            ClientSize = new Size(760, 540);
            MinimumSize = new Size(700, 500);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Base;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            DoubleBuffered = true;
            Theme.StyleWindow(this);

            Label title = MakeLabel(game.Name + " health", Theme.Title, Theme.Text, 24, 18);
            Label intro = MakeLabel("Checks local Goldberg, game-matched GSE and CODEX/RUNE/FLT/TENOKE/OnlineFix data. Scanning never changes files.", Theme.Small, Theme.Muted, 24, 52);
            intro.SetBounds(24, 52, 712, 22);
            summary = MakeLabel("", Theme.BodyStrong, Theme.Muted, 24, 82);
            summary.SetBounds(24, 82, 712, 22);

            fileList = new ListBox
            {
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 72,
                IntegralHeight = false,
                Font = Theme.Body
            };
            fileList.SetBounds(24, 112, 712, 330);
            fileList.DrawItem += FileList_DrawItem;
            fileList.SelectedIndexChanged += (s, e) => UpdateRestoreButton();

            Label safetyHint = MakeLabel("Restore uses a selected backup, asks before writing, and saves a safety copy first.", Theme.Small, Theme.Muted, 24, 450);
            safetyHint.SetBounds(24, 450, 712, 20);

            restoreButton = new FlatButton { Text = "Restore file from backup", Kind = ButtonKind.Primary, Enabled = false };
            restoreButton.SetBounds(340, 478, 194, 38);
            restoreButton.Click += (s, e) => RestoreSelectedFile();

            FlatButton rescanButton = new FlatButton { Text = "Rescan", Kind = ButtonKind.Secondary };
            rescanButton.SetBounds(544, 478, 92, 38);
            rescanButton.Click += (s, e) => RefreshReport();

            FlatButton closeButton = new FlatButton { Text = "Close", Kind = ButtonKind.Secondary };
            closeButton.SetBounds(646, 478, 90, 38);
            closeButton.Click += (s, e) => Close();

            Controls.Add(title);
            Controls.Add(intro);
            Controls.Add(summary);
            Controls.Add(fileList);
            Controls.Add(safetyHint);
            Controls.Add(restoreButton);
            Controls.Add(rescanButton);
            Controls.Add(closeButton);

            RefreshReport();
        }

        private void RefreshReport()
        {
            items = AchievementHealthService.Scan(game);
            fileList.BeginUpdate();
            fileList.Items.Clear();
            foreach (AchievementHealthItem item in items) fileList.Items.Add(item);
            fileList.EndUpdate();
            fileList.Invalidate();

            int errors = items.Count(item => item.Severity == AchievementHealthSeverity.Error);
            int healthy = items.Count(item => item.Severity == AchievementHealthSeverity.Healthy);
            int warnings = items.Count(item => item.Severity == AchievementHealthSeverity.Warning);
            if (errors > 0)
            {
                summary.Text = errors + (errors == 1 ? " issue found." : " issues found.");
                summary.ForeColor = Theme.Danger;
            }
            else if (healthy > 0)
            {
                summary.Text = healthy + (healthy == 1 ? " file checked; no read errors." : " files checked; no read errors.");
                summary.ForeColor = Theme.Good;
            }
            else
            {
                summary.Text = warnings > 0 ? "No supported local achievement data was found." : "No files were checked.";
                summary.ForeColor = Theme.Muted;
            }
            UpdateRestoreButton();
        }

        private void UpdateRestoreButton()
        {
            AchievementHealthItem? selected = fileList.SelectedItem as AchievementHealthItem;
            restoreButton.Enabled = selected?.CanRestoreFromBackup == true;
        }

        private void RestoreSelectedFile()
        {
            AchievementHealthItem? selected = fileList.SelectedItem as AchievementHealthItem;
            if (selected == null || !selected.CanRestoreFromBackup || selected.Path.Length == 0) return;

            using (RestoreWindow window = new RestoreWindow(owner, game.AppId, selected.Path))
                window.ShowDialog(this);
            RefreshReport();
        }

        private void FileList_DrawItem(object? sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= items.Count) return;
            AchievementHealthItem item = items[e.Index];
            Graphics g = e.Graphics;
            Theme.Smooth(g);
            Rectangle row = new Rectangle(e.Bounds.X + 2, e.Bounds.Y + 2, e.Bounds.Width - 4, e.Bounds.Height - 4);
            using (GraphicsPath path = Theme.RoundedRect(row, 8f))
            using (SolidBrush fill = new SolidBrush((e.State & DrawItemState.Selected) == DrawItemState.Selected ? Theme.Hover : Theme.Surface))
            {
                g.FillPath(fill, path);
            }

            Color color = item.Severity == AchievementHealthSeverity.Error
                ? Theme.Danger
                : item.Severity == AchievementHealthSeverity.Warning ? Theme.Accent : Theme.Good;
            string status = item.Severity == AchievementHealthSeverity.Error ? "Issue" :
                item.Severity == AchievementHealthSeverity.Warning ? "Check" : "Healthy";
            Theme.DrawText(g, item.Source + "  ·  " + status, Theme.BodyStrong, color,
                new Rectangle(row.X + 12, row.Y + 6, row.Width - 24, 18), TextFormatFlags.EndEllipsis);
            Theme.DrawText(g, item.Path.Length == 0 ? item.Message : item.Path, Theme.Small, Theme.Muted,
                new Rectangle(row.X + 12, row.Y + 26, row.Width - 24, 16), TextFormatFlags.EndEllipsis);
            if (item.Path.Length > 0)
                Theme.DrawText(g, item.Message, Theme.Small, Theme.TextDim,
                    new Rectangle(row.X + 12, row.Y + 44, row.Width - 24, 16), TextFormatFlags.EndEllipsis);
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
