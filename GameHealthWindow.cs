using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
            Label intro = MakeLabel("Checks tracking (names, progress, watchers) and the local achievement files. Scanning never changes files.", Theme.Small, Theme.Muted, 24, 52);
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

            Label safetyHint = MakeLabel("Repair selects the newest valid backup, asks before writing, and saves a safety copy first.", Theme.Small, Theme.Muted, 24, 450);
            safetyHint.SetBounds(24, 450, 712, 20);

            restoreButton = new FlatButton { Text = "Repair selected issue", Kind = ButtonKind.Primary, Enabled = false };
            restoreButton.SetBounds(340, 478, 194, 38);
            restoreButton.Click += async (s, e) => await OnRepairButtonAsync();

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
            restoreButton.Text = "Repair selected issue";
            items = TrackingHealthService.ScanAll(game);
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
            if (selected != null && selected.FixId.Length > 0)
            {
                restoreButton.Text = selected.FixLabel;   // a tracking fix: it does not touch the game's files
                restoreButton.Enabled = true;
                return;
            }
            restoreButton.Text = "Repair selected issue";
            restoreButton.Enabled = selected?.CanRestoreFromBackup == true;
        }

        private async Task OnRepairButtonAsync()
        {
            AchievementHealthItem? selected = fileList.SelectedItem as AchievementHealthItem;
            if (selected == null || selected.FixId.Length == 0)
            {
                await RepairSelectedFileAsync();
                return;
            }

            restoreButton.Enabled = false;
            switch (selected.FixId)
            {
                case TrackingHealthService.FixReloadNames:
                    restoreButton.Text = "Loading names...";
                    Program.TriggerDataDownload(new List<TrackedGame> { game }, owner.SavedApiKey);
                    await Task.Delay(4000);   // the download runs in the background
                    break;
                case TrackingHealthService.FixRebuildProgress:
                    restoreButton.Text = "Rebuilding...";
                    await Task.Run(() => Program.RebuildProgress(game.AppId));
                    break;
                case TrackingHealthService.FixRestartWatchers:
                    restoreButton.Text = "Restarting...";
                    Program.UpdateWatchers(owner.GetTrackedGames());
                    break;
            }
            if (IsDisposed) return;
            RefreshReport();
        }

        private async Task RepairSelectedFileAsync()
        {
            AchievementHealthItem? selected = fileList.SelectedItem as AchievementHealthItem;
            if (selected == null || !selected.CanRestoreFromBackup || selected.Path.Length == 0) return;

            restoreButton.Enabled = false;
            restoreButton.Text = "Finding backup...";
            AchievementRepairCandidate? candidate;
            try
            {
                candidate = await Task.Run(() => AchievementHealthService.FindLatestValidBackup(game, selected));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is System.Security.SecurityException || ex is InvalidOperationException)
            {
                MessageBox.Show(this, "Could not check the configured backups.\n\n" + ex.Message,
                    "Game Health", MessageBoxButtons.OK, MessageBoxIcon.Error);
                ResetRepairButton();
                return;
            }

            if (IsDisposed) return;
            if (candidate == null)
            {
                DialogResult browse = MessageBox.Show(this,
                    "No valid copy of this exact file was found in the configured backup folder. Would you like to browse for another backup?",
                    "No matching backup", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (browse == DialogResult.Yes)
                {
                    using (RestoreWindow window = new RestoreWindow(owner, game.AppId, selected.Path))
                        window.ShowDialog(this);
                    RefreshReport();
                }
                ResetRepairButton();
                return;
            }

            if (!IsSameIssue(selected))
            {
                MessageBox.Show(this, "The file changed since the scan. No repair was made. Rescan the game and try again.",
                    "Game Health", MessageBoxButtons.OK, MessageBoxIcon.Information);
                RefreshReport();
                return;
            }

            string question = "Replace this achievement file?\n\n" + selected.Path + "\n\n" +
                              "Backup: " + Path.GetFileName(candidate.BackupPath) + " (" +
                              candidate.BackupTime.ToLocalTime().ToString("d MMM yyyy, HH:mm") + ")\n\n" +
                              "Progress earned after this backup may be lost. Close the game first. " +
                              "A safety copy of the current file will be made before replacing it.";
            if (MessageBox.Show(this, question, "Repair achievement file", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                ResetRepairButton();
                return;
            }

            if (!IsSameIssue(selected))
            {
                MessageBox.Show(this, "The file changed while you were confirming. No repair was made. Rescan the game and try again.",
                    "Game Health", MessageBoxButtons.OK, MessageBoxIcon.Information);
                RefreshReport();
                return;
            }

            restoreButton.Text = "Repairing...";
            RestoreResult result = await Task.Run(() =>
                RestoreService.Apply(candidate.BackupPath, new List<RestoreGroup> { candidate.Group }));
            if (IsDisposed) return;

            if (result.Failed > 0 || result.Restored != 1)
            {
                string problem = result.Problems.Count > 0 ? "\n\n" + result.Problems[0] : "";
                MessageBox.Show(this, "The file was not repaired. " +
                    (result.SafetyCopy.Length == 0 ? "No replacement was completed." : "Check the safety copy before trying again.") +
                    problem, "Repair failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            else
            {
                string safetyCopy = result.SafetyCopy.Length > 0
                    ? "Safety copy: " + result.SafetyCopy
                    : "No existing file needed a safety copy.";
                MessageBox.Show(this, "The achievement file was restored from the valid backup.\n\n" + safetyCopy,
                    "Repair complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            ResetRepairButton();
            RefreshReport();
        }

        private void ResetRepairButton()
        {
            restoreButton.Text = "Repair selected issue";
            UpdateRestoreButton();
        }

        private bool IsSameIssue(AchievementHealthItem original)
        {
            AchievementHealthItem? current = AchievementHealthService.Scan(game)
                .FirstOrDefault(item => string.Equals(item.Path, original.Path, StringComparison.OrdinalIgnoreCase));
            return current?.Severity == AchievementHealthSeverity.Error &&
                   current.FileLength == original.FileLength &&
                   current.FileLastWriteUtc == original.FileLastWriteUtc;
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
