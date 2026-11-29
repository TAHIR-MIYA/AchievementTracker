using System;
using System.Drawing;
using System.Windows.Forms;

namespace AchievementTracker
{
    public sealed class GameNotificationSettingsWindow : Form
    {
        private readonly TrackedGame game;
        private static readonly string[] PositionValues = { "", "top-left", "top-right", "bottom-left", "bottom-right" };
        private static readonly int[] DurationValues = { 0, 3, 5, 8, 12 };
        private static readonly string[] StyleValues = { "", "classic", "steam", "playstation", "xbox", "minimal" };

        public GameNotificationSettingsWindow(TrackedGame game)
        {
            this.game = game;
            game.NormalizeNotificationSettings();

            Text = game.Name + " - Notification settings";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ClientSize = new Size(560, 580);
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Base;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Theme.StyleWindow(this);

            Label title = MakeLabel(game.Name, Theme.Title, Theme.Text, 24, 18);
            Label intro = MakeLabel("Choose what this game uses. Global keeps following Settings > Popups.", Theme.Small, Theme.Muted, 24, 54);
            intro.Size = new Size(512, 24);

            Label positionLabel = MakeLabel("Popup position", Theme.BodyStrong, Theme.Text, 24, 88);
            SegmentedControl positionPicker = new SegmentedControl
            {
                Items = new[] { "Global", "Top left", "Top right", "Bottom left", "Bottom right" },
                Backdrop = Theme.Base
            };
            positionPicker.SetBounds(24, 112, 512, 38);
            positionPicker.SelectedIndex = Array.IndexOf(PositionValues, game.NotificationPosition);

            Label durationLabel = MakeLabel("Popup duration", Theme.BodyStrong, Theme.Text, 24, 168);
            SegmentedControl durationPicker = new SegmentedControl
            {
                Items = new[] { "Global", "3 sec", "5 sec", "8 sec", "12 sec" },
                Backdrop = Theme.Base
            };
            durationPicker.SetBounds(24, 192, 512, 38);
            durationPicker.SelectedIndex = Array.IndexOf(DurationValues, game.NotificationSeconds);

            Label styleLabel = MakeLabel("Popup style", Theme.BodyStrong, Theme.Text, 24, 248);
            SegmentedControl stylePicker = new SegmentedControl
            {
                Items = new[] { "Global", "Classic", "Steam", "PlayStation", "Xbox", "Minimal" },
                Backdrop = Theme.Base
            };
            stylePicker.SetBounds(24, 272, 512, 38);
            stylePicker.SelectedIndex = Array.IndexOf(StyleValues, game.NotificationStyle);

            Label volumeLabel = MakeLabel("Sound volume", Theme.BodyStrong, Theme.Text, 24, 328);
            ToggleSwitch useGlobalVolume = new ToggleSwitch
            {
                Checked = !game.NotificationVolume.HasValue,
                Backdrop = Theme.Base,
                Location = new Point(364, 328)
            };
            Label useGlobalVolumeLabel = MakeLabel("Use global volume", Theme.Small, Theme.Muted, 416, 331);
            useGlobalVolumeLabel.Size = new Size(120, 22);
            Label volumeValue = MakeLabel("", Theme.Small, Theme.Muted, 492, 364);
            volumeValue.Size = new Size(44, 22);
            volumeValue.TextAlign = ContentAlignment.MiddleRight;
            ModernSlider volumeSlider = new ModernSlider
            {
                Value = game.NotificationVolume ?? AppSettings.Current.SoundVolume,
                Backdrop = Theme.Base,
                Enabled = game.NotificationVolume.HasValue
            };
            volumeSlider.SetBounds(24, 360, 452, 28);
            volumeSlider.ValueChanged += (s, e) => volumeValue.Text = volumeSlider.Value + "%";
            volumeSlider.ValueCommitted += (s, e) => volumeValue.Text = volumeSlider.Value + "%";
            useGlobalVolume.CheckedChanged += (s, e) =>
            {
                volumeSlider.Enabled = !useGlobalVolume.Checked;
                volumeValue.Text = (useGlobalVolume.Checked ? AppSettings.Current.SoundVolume : volumeSlider.Value) + "%";
            };
            volumeValue.Text = (game.NotificationVolume ?? AppSettings.Current.SoundVolume) + "%";

            Label progressLabel = MakeLabel("Progress milestone popups", Theme.BodyStrong, Theme.Text, 24, 420);
            Label progressHint = MakeLabel("Global follows the switch in Settings > Popups.", Theme.Small, Theme.Muted, 24, 442);
            SegmentedControl progressPicker = new SegmentedControl
            {
                Items = new[] { "Global", "On", "Off" },
                Backdrop = Theme.Base
            };
            progressPicker.SetBounds(24, 466, 300, 38);
            progressPicker.SelectedIndex = game.ProgressNotifications.HasValue
                ? (game.ProgressNotifications.Value ? 1 : 2)
                : 0;

            FlatButton saveButton = new FlatButton { Text = "Save settings", Kind = ButtonKind.Primary };
            saveButton.SetBounds(316, 520, 128, 38);
            saveButton.Click += (s, e) =>
            {
                game.NotificationPosition = PositionValues[positionPicker.SelectedIndex];
                game.NotificationSeconds = DurationValues[durationPicker.SelectedIndex];
                game.NotificationStyle = StyleValues[stylePicker.SelectedIndex];
                game.NotificationVolume = useGlobalVolume.Checked ? (int?)null : volumeSlider.Value;
                game.ProgressNotifications = progressPicker.SelectedIndex == 0
                    ? (bool?)null
                    : progressPicker.SelectedIndex == 1;
                DialogResult = DialogResult.OK;
                Close();
            };

            FlatButton cancelButton = new FlatButton { Text = "Cancel", Kind = ButtonKind.Secondary };
            cancelButton.SetBounds(452, 520, 84, 38);
            cancelButton.Click += (s, e) =>
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };

            Controls.Add(title);
            Controls.Add(intro);
            Controls.Add(positionLabel);
            Controls.Add(positionPicker);
            Controls.Add(durationLabel);
            Controls.Add(durationPicker);
            Controls.Add(styleLabel);
            Controls.Add(stylePicker);
            Controls.Add(volumeLabel);
            Controls.Add(useGlobalVolume);
            Controls.Add(useGlobalVolumeLabel);
            Controls.Add(volumeSlider);
            Controls.Add(volumeValue);
            Controls.Add(progressLabel);
            Controls.Add(progressHint);
            Controls.Add(progressPicker);
            Controls.Add(saveButton);
            Controls.Add(cancelButton);
            KeyPreview = true;
            KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Escape) return;
                DialogResult = DialogResult.Cancel;
                Close();
            };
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
