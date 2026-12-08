using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace AchievementTracker
{
    public class TrackedGame
    {
        public string Name { get; set; } = "";
        public string AppId { get; set; } = "";

        // Loaded at runtime from Steam, never saved to tracked_games.json
        [JsonIgnore]
        public Image? Cover { get; set; }

        // Save folders you added by hand (the community database is used on top of these)
        public List<string> SavePaths { get; set; } = new List<string>();

        // Where the game is installed, when known (from "Detect from .exe")
        public string InstallDir { get; set; } = "";

        public string NotificationPosition { get; set; } = "";
        public int NotificationSeconds { get; set; }
        public int? NotificationVolume { get; set; }
        public string NotificationStyle { get; set; } = "";
        public bool? ProgressNotifications { get; set; }

        public void NormalizeNotificationSettings()
        {
            NotificationPosition ??= "";
            string[] positions = { "", "top-left", "top-right", "bottom-left", "bottom-right" };
            NotificationPosition = positions.FirstOrDefault(position =>
                string.Equals(position, NotificationPosition, StringComparison.OrdinalIgnoreCase)) ?? "";
            if (!new[] { 0, 3, 5, 8, 12 }.Contains(NotificationSeconds)) NotificationSeconds = 0;
            if (NotificationVolume.HasValue) NotificationVolume = Math.Max(0, Math.Min(100, NotificationVolume.Value));
            NotificationStyle ??= "";
            if (NotificationStyle.Length > 0 && !PopupStyles.IsValid(NotificationStyle)) NotificationStyle = "";
        }

        public override string ToString() => Name;
    }

    public class MainWindow : Form
    {
        private const int WmHotkey = 0x0312;
        private const int OverlayHotkeyId = 0x4154;
        private const uint ModControl = 0x0002;
        private const uint ModShift = 0x0004;
        private const uint ModNoRepeat = 0x4000;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint virtualKey);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        private List<TrackedGame> games = new List<TrackedGame>();
        private readonly string gamesFilePath = AppPaths.UserDataFile("tracked_games.json");
        public string SavedApiKey { get; private set; } = "";
        private GameDetailsWindow? achievementOverlay;
        private bool overlayHotkeyRegistered;
        private bool overlayHotkeyWarningShown;

        // Header
        private Panel header = null!;
        private PictureBox logo = null!;
        private Label titleLabel = null!;
        private Label subtitleLabel = null!;
        private FlatButton libraryTab = null!;
        private FlatButton activityTab = null!;
        private FlatButton backupTab = null!;
        private FlatButton settingsTab = null!;
        private StatusPill statusPill = null!;

        // Pages
        private Panel libraryPage = null!;
        private Panel settingsPage = null!;
        private Panel activityPage = null!;
        private Panel backupPage = null!;

        // Backup page
        private Label backupStatus = null!;

        // Activity page
        private RowListBox activityList = null!;
        private Label activityEmpty = null!;
        private Label activitySummary = null!;
        private StatTile tileWeek = null!;
        private StatTile tileRarest = null!;
        private StatTile tileTopGame = null!;
        private StatTile tileStreak = null!;

        // Library page
        private RowListBox gameList = null!;
        private FlowLayoutPanel gameGrid = null!;
        private readonly List<LibraryGameTile> gameTiles = new List<LibraryGameTile>();
        private Label emptyLabel = null!;
        private Label gameCountLabel = null!;
        private LibraryHero libraryHero = null!;
        private ModernTextBox gameSearchInput = null!;
        private ModernTextBox nameInput = null!;
        private ModernTextBox appIdInput = null!;
        private Label lookupHint = null!;
        private readonly System.Windows.Forms.Timer lookupTimer = new System.Windows.Forms.Timer { Interval = 650 };
        private int lookupVersion;
        private string lastAutoName = "";
        private Label detailHint = null!;
        private AvatarBox detailAvatar = null!;
        private Label detailName = null!;
        private Label detailId = null!;
        private FlatButton viewButton = null!;
        private FlatButton removeButton = null!;
        private FlatButton healthButton = null!;
        private FlatButton notificationSettingsButton = null!;
        private Label savesCaption = null!;
        private Label savesStatus = null!;
        private FlatButton findSavesButton = null!;
        private FlatButton addFolderButton = null!;
        private FlatButton clearFoldersButton = null!;
        private string pendingInstallDir = "";

        // Settings page
        private ModernTextBox apiInput = null!;
        private ToggleSwitch startupToggle = null!;
        private bool updatingStartupToggle;

        public MainWindow()
        {
            Text = "Achievement Tracker";
            ClientSize = new Size(1080, 680);
            MinimumSize = new Size(960, 660);
            BackColor = Theme.Base;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;

            System.Drawing.Icon? appIcon = AppPaths.LoadIcon();
            if (appIcon != null) Icon = appIcon;
            Theme.StyleWindow(this);

            LoadGames();
            LoadSettings();

            Panel body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(28, 4, 28, 28), BackColor = Theme.Base };
            libraryPage = BuildLibraryPage();
            settingsPage = BuildSettingsPage();
            settingsPage.Visible = false;
            activityPage = BuildActivityPage();
            activityPage.Visible = false;
            backupPage = BuildBackupPage();
            backupPage.Visible = false;
            body.Controls.Add(libraryPage);
            body.Controls.Add(activityPage);
            body.Controls.Add(backupPage);
            body.Controls.Add(settingsPage);

            BuildHeader();

            // Fill first, then Top (WinForms docks later-added controls first)
            Controls.Add(body);
            Controls.Add(header);

            RefreshGameListUI();
            UpdateStatus();
            LayoutHeader();
            foreach (TrackedGame game in games) LoadCoverInBackground(game);

            RefreshBackupStatus();
            Program.ProgressChanged += (s, e) =>
            {
                // after an unlock, or when the achievement names finish downloading
                try
                {
                    if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(() => { gameGrid.Invalidate(true); UpdateDetail(); UpdateLibraryHero(); }));
                    HealthDigest.Request();
                }
                catch { }
            };
            BackupService.Completed += (s, e) =>
            {
                try { if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(RefreshBackupStatus)); } catch { }
            };
            BackupService.StartupCheck();

            RefreshActivity();
            UnlockHistory.Changed += (s, e) =>
            {
                try { if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(RefreshActivity)); } catch { }
            };

            HealthDigest.Changed += (s, e) =>
            {
                // a game got (or lost) a problem mark
                try
                {
                    if (IsHandleCreated && !IsDisposed)
                        BeginInvoke(new Action(() => { gameGrid.Invalidate(true); UpdateDetail(); }));
                }
                catch { }
            };
            HealthDigest.Start(() => games.ToList());

            SessionTracker.Changed += (s, e) =>
            {
                // a game just closed: redraw the Library cards so the new play time shows
                try
                {
                    if (IsHandleCreated && !IsDisposed)
                        BeginInvoke(new Action(() => { foreach (LibraryGameTile tile in gameTiles) tile.Invalidate(); UpdateLibraryHero(); }));
                }
                catch { }
            };

            _ = Handle;
        }

        // ------------------------------------------------------------------ small helpers

        private static Label MakeLabel(string text, Font font, Color color, Color back)
        {
            return new Label { Text = text, Font = font, ForeColor = color, BackColor = back, AutoSize = true };
        }

        private static CardPanel NewCard()
        {
            return new CardPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        }

        private static TableLayoutPanel NewTable(int columns, int rows)
        {
            return new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = columns,
                RowCount = rows,
                BackColor = Theme.Base,
                Margin = Padding.Empty,
                Padding = Padding.Empty
            };
        }

        // Briefly swaps a button's text to confirm an action ("Copied", "Saved"...) instead of a modal dialog.
        private static void FlashText(FlatButton button, string temporaryText)
        {
            if (button.Tag is string) return;
            button.Tag = button.Text;
            button.Text = temporaryText;
            System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1600 };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                timer.Dispose();
                if (button.IsDisposed) return;
                button.Text = (string)button.Tag!;
                button.Tag = null;
            };
            timer.Start();
        }

        // ------------------------------------------------------------------ header

        private void BuildHeader()
        {
            header = new Panel { Dock = DockStyle.Top, Height = 76, BackColor = Theme.Base };

            logo = new PictureBox { Size = new Size(32, 32), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Theme.Base };
            try
            {
                System.Drawing.Icon? logoIcon = AppPaths.LoadIcon();
                if (logoIcon != null) logo.Image = new System.Drawing.Icon(logoIcon, new Size(32, 32)).ToBitmap();
            }
            catch { }
            logo.Visible = logo.Image != null;

            titleLabel = MakeLabel("Achievement Tracker", Theme.Title, Theme.Text, Theme.Base);
            subtitleLabel = MakeLabel("", Theme.Small, Theme.Muted, Theme.Base);

            libraryTab = new FlatButton { Text = "Library", Kind = ButtonKind.Ghost, Backdrop = Theme.Base, Size = new Size(80, 40), Active = true };
            activityTab = new FlatButton { Text = "Activity", Kind = ButtonKind.Ghost, Backdrop = Theme.Base, Size = new Size(80, 40) };
            backupTab = new FlatButton { Text = "Backup", Kind = ButtonKind.Ghost, Backdrop = Theme.Base, Size = new Size(80, 40) };
            settingsTab = new FlatButton { Text = "Settings", Kind = ButtonKind.Ghost, Backdrop = Theme.Base, Size = new Size(80, 40) };
            libraryTab.Click += (s, e) => ShowPage(0);
            activityTab.Click += (s, e) => ShowPage(1);
            backupTab.Click += (s, e) => ShowPage(2);
            settingsTab.Click += (s, e) => ShowPage(3);

            statusPill = new StatusPill { Backdrop = Theme.Base };

            header.Controls.Add(logo);
            header.Controls.Add(titleLabel);
            header.Controls.Add(subtitleLabel);
            header.Controls.Add(libraryTab);
            header.Controls.Add(activityTab);
            header.Controls.Add(backupTab);
            header.Controls.Add(settingsTab);
            header.Controls.Add(statusPill);
            header.Resize += (s, e) => LayoutHeader();
        }

        private void LayoutHeader()
        {
            if (header == null) return;
            int x = logo.Visible ? 70 : 28;
            logo.Location = new Point(28, 22);
            titleLabel.Location = new Point(x, 12);
            subtitleLabel.Location = new Point(x + 2, 46);

            statusPill.Location = new Point(header.Width - 28 - statusPill.Width, (header.Height - statusPill.Height) / 2);

            int tabsWidth = libraryTab.Width + activityTab.Width + backupTab.Width + settingsTab.Width + 24;
            int tabsX = Math.Max((header.Width - tabsWidth) / 2, titleLabel.Right + 20);
            libraryTab.Location = new Point(tabsX, 18);
            activityTab.Location = new Point(libraryTab.Right + 8, 18);
            backupTab.Location = new Point(activityTab.Right + 8, 18);
            settingsTab.Location = new Point(backupTab.Right + 8, 18);
        }

        private void ShowPage(int page)   // 0 = Library, 1 = Activity, 2 = Backup, 3 = Settings
        {
            libraryPage.Visible = page == 0;
            activityPage.Visible = page == 1;
            backupPage.Visible = page == 2;
            settingsPage.Visible = page == 3;
            libraryTab.Active = page == 0;
            activityTab.Active = page == 1;
            backupTab.Active = page == 2;
            settingsTab.Active = page == 3;
        }

        public void ToggleAchievementOverlay()
        {
            if (achievementOverlay != null && !achievementOverlay.IsDisposed)
            {
                achievementOverlay.Close();
                achievementOverlay = null;
                return;
            }

            IntPtr foreground = GetForegroundWindow();
            TrackedGame? game = FindForegroundGame(foreground) ?? SelectedGame;
            if (game == null && games.Count == 1) game = games[0];
            if (game == null)
            {
                MessageBox.Show(this,
                    "Select a game in the Library, then use Ctrl+Shift+K while playing it to open the achievement overlay.",
                    "Achievement overlay", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Screen targetScreen = foreground != IntPtr.Zero ? Screen.FromHandle(foreground) : Screen.FromControl(this);
            GameDetailsWindow overlay = new GameDetailsWindow(game, SavedApiKey, isOverlay: true, targetScreen: targetScreen);
            achievementOverlay = overlay;
            overlay.FormClosed += (s, e) =>
            {
                if (ReferenceEquals(achievementOverlay, overlay)) achievementOverlay = null;
            };
            overlay.Show();
        }

        private TrackedGame? FindForegroundGame(IntPtr foreground)
        {
            if (foreground == IntPtr.Zero) return null;
            GetWindowThreadProcessId(foreground, out uint processId);
            if (processId == 0) return null;

            try
            {
                using Process process = Process.GetProcessById((int)processId);
                string? executable = process.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(executable)) return null;
                string fullExecutable = Path.GetFullPath(executable);

                foreach (TrackedGame game in games)
                {
                    if (string.IsNullOrWhiteSpace(game.InstallDir)) continue;
                    string installDir = Path.GetFullPath(game.InstallDir);
                    string relative = Path.GetRelativePath(installDir, fullExecutable);
                    if (relative != ".." &&
                        !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                        !Path.IsPathRooted(relative))
                        return game;
                }
            }
            catch (Exception ex) when (ex is ArgumentException ||
                                       ex is InvalidOperationException ||
                                       ex is System.ComponentModel.Win32Exception ||
                                       ex is UnauthorizedAccessException ||
                                       ex is IOException)
            {
                System.Diagnostics.Debug.WriteLine("Could not identify the foreground game: " + ex.Message);
            }

            return null;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            overlayHotkeyRegistered = RegisterHotKey(Handle, OverlayHotkeyId, ModControl | ModShift | ModNoRepeat, (uint)Keys.K);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (overlayHotkeyRegistered)
            {
                UnregisterHotKey(Handle, OverlayHotkeyId);
                overlayHotkeyRegistered = false;
            }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmHotkey && m.WParam.ToInt32() == OverlayHotkeyId)
            {
                ToggleAchievementOverlay();
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            LayoutHeader();
            if (!overlayHotkeyRegistered && !overlayHotkeyWarningShown)
            {
                overlayHotkeyWarningShown = true;
                MessageBox.Show(this,
                    "Ctrl+Shift+K is already in use by another application, so the global shortcut couldn't be registered. You can still open or close the overlay from the system tray menu.",
                    "Achievement overlay shortcut", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void UpdateStatus()
        {
            if (!AppSettings.Current.ObsOverlay) statusPill.SetStatus("OBS overlay is off", Theme.Muted);
            else if (OverlayServer.IsRunning) statusPill.SetStatus("OBS overlay is running", Theme.Good);
            else statusPill.SetStatus("OBS overlay failed to start", Theme.Danger);
            LayoutHeader();
        }

        // ------------------------------------------------------------------ library page

        private Panel BuildLibraryPage()
        {
            Panel page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Base };

            TableLayoutPanel layout = NewTable(3, 1);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 16));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 340));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            // ---- Left: your games
            CardPanel listCard = NewCard();
            Label listTitle = MakeLabel("Your library", Theme.Heading, Theme.Text, Theme.Surface);
            gameCountLabel = MakeLabel("", Theme.Small, Theme.Muted, Theme.Surface);
            libraryHero = new LibraryHero();
            gameSearchInput = new ModernTextBox { PlaceholderText = "Search games by name or App ID" };
            gameSearchInput.Inner.TextChanged += (s, e) => RefreshGameListUI();

            gameList = new RowListBox { ItemHeight = 64, Visible = false, TabStop = false };
            gameList.SelectedIndexChanged += (s, e) =>
            {
                UpdateGameTileSelection();
                UpdateDetail();
            };

            gameGrid = new FlowLayoutPanel
            {
                AutoScroll = true,
                BackColor = Theme.Surface,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(6),
                WrapContents = true
            };
            gameGrid.Resize += (s, e) => ResizeGameTiles();

            emptyLabel = new Label
            {
                Text = "Your library is empty.\nAdd a game on the right, or detect it from its .exe.",
                Font = Theme.Body,
                ForeColor = Theme.Muted,
                BackColor = Theme.Surface,
                TextAlign = ContentAlignment.MiddleCenter
            };

            listCard.Controls.Add(listTitle);
            listCard.Controls.Add(gameCountLabel);
            listCard.Controls.Add(libraryHero);
            listCard.Controls.Add(gameSearchInput);
            listCard.Controls.Add(gameGrid);
            listCard.Controls.Add(gameList);
            listCard.Controls.Add(emptyLabel);
            emptyLabel.BringToFront();
            listCard.Resize += (s, e) =>
            {
                listTitle.Location = new Point(20, 16);
                gameCountLabel.Location = new Point(listCard.Width - 120, 18);
                gameCountLabel.Width = 100;
                gameCountLabel.TextAlign = ContentAlignment.MiddleRight;
                libraryHero.SetBounds(14, 46, listCard.Width - 28, 92);
                gameSearchInput.SetBounds(14, 148, listCard.Width - 28, 38);
                gameGrid.SetBounds(10, 196, listCard.Width - 20, Math.Max(10, listCard.Height - 206));
                gameList.SetBounds(0, 0, 1, 1);
                emptyLabel.SetBounds(30, 196, Math.Max(10, listCard.Width - 60), Math.Max(10, listCard.Height - 206));
                ResizeGameTiles();
            };

            // ---- Right column: add card + selected-game card
            TableLayoutPanel right = NewTable(1, 3);
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 252));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 16));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            right.Controls.Add(BuildAddCard(), 0, 0);
            right.Controls.Add(BuildDetailCard(), 0, 2);

            layout.Controls.Add(listCard, 0, 0);
            layout.Controls.Add(right, 2, 0);
            page.Controls.Add(layout);
            return page;
        }

        private CardPanel BuildAddCard()
        {
            CardPanel card = NewCard();

            Label title = MakeLabel("Add a game", Theme.Heading, Theme.Text, Theme.Surface);
            Label nameCaption = MakeLabel("Game name", Theme.Small, Theme.Muted, Theme.Surface);
            Label idCaption = MakeLabel("Steam App ID", Theme.Small, Theme.Muted, Theme.Surface);

            nameInput = new ModernTextBox { PlaceholderText = "Filled in from the App ID" };
            appIdInput = new ModernTextBox { PlaceholderText = "367520" };
            nameInput.Submitted += (s, e) => appIdInput.Inner.Focus();
            appIdInput.Submitted += (s, e) => AddGame();

            lookupHint = new Label { Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Theme.Surface, AutoEllipsis = true };

            // Type an App ID, pause, and the game's real name is fetched from Steam.
            appIdInput.Inner.TextChanged += (s, e) =>
            {
                lookupTimer.Stop();
                lookupVersion++;
                string id = appIdInput.Value.Trim();
                if (id.Length < 3 || !id.All(char.IsDigit)) { SetLookupHint("", Theme.Muted); return; }
                SetLookupHint("Checking Steam...", Theme.Muted);
                lookupTimer.Start();
            };
            lookupTimer.Tick += async (s, e) =>
            {
                lookupTimer.Stop();
                await RunLookupAsync();
            };

            FlatButton addButton = new FlatButton { Text = "Add game", Kind = ButtonKind.Primary };
            addButton.Click += (s, e) => AddGame();

            FlatButton detectButton = new FlatButton { Text = "Detect from .exe", Kind = ButtonKind.Secondary };
            detectButton.Click += (s, e) => AutoDetect(detectButton);

            FlatButton smartFindButton = new FlatButton { Text = "Smart Find: look for games on this PC", Kind = ButtonKind.Secondary };
            smartFindButton.Click += (s, e) =>
            {
                using (SmartFindWindow window = new SmartFindWindow(this)) window.ShowDialog(this);
            };

            card.Controls.Add(title);
            card.Controls.Add(nameCaption);
            card.Controls.Add(idCaption);
            card.Controls.Add(nameInput);
            card.Controls.Add(appIdInput);
            card.Controls.Add(lookupHint);
            card.Controls.Add(addButton);
            card.Controls.Add(detectButton);
            card.Controls.Add(smartFindButton);

            card.Resize += (s, e) =>
            {
                int w = card.Width - 40;
                int idW = 112;
                title.Location = new Point(20, 16);
                nameCaption.Location = new Point(20, 48);
                idCaption.Location = new Point(20 + w - idW, 48);
                nameInput.SetBounds(20, 70, w - idW - 12, 38);
                appIdInput.SetBounds(20 + w - idW, 70, idW, 38);
                lookupHint.SetBounds(20, 114, w, 18);
                addButton.SetBounds(20, 142, 112, 38);
                detectButton.SetBounds(140, 142, 152, 38);
                smartFindButton.SetBounds(20, 190, w, 38);
            };
            return card;
        }

        private void SetLookupHint(string text, Color color)
        {
            lookupHint.Text = text;
            lookupHint.ForeColor = color;
        }

        private async Task RunLookupAsync()
        {
            string id = appIdInput.Value.Trim();
            int version = ++lookupVersion;
            LookupResult result = await SteamStore.LookupAsync(id);
            if (version != lookupVersion || IsDisposed) return;   // the user kept typing: ignore this answer

            if (result.Status == LookupStatus.Found)
            {
                SetLookupHint("Found on Steam: " + result.Name, Theme.Good);
                string current = nameInput.Value.Trim();
                if (current.Length == 0 || current == lastAutoName)
                {
                    nameInput.Value = result.Name;
                    lastAutoName = result.Name;
                }
            }
            else if (result.Status == LookupStatus.NotFound)
            {
                SetLookupHint("Steam doesn't know this App ID. Check the number.", Theme.Danger);
            }
            else
            {
                SetLookupHint("Couldn't reach Steam to check this App ID.", Theme.Muted);
            }
        }

        // Downloads (or loads from the disk cache) the cover art and repaints when it arrives.
        private void LoadCoverInBackground(TrackedGame game)
        {
            if (game.Cover != null) return;
            Task.Run(async () =>
            {
                Image? image = await SteamStore.GetCoverAsync(game.AppId);
                if (image == null) return;
                if (IsDisposed) { image.Dispose(); return; }
                game.Cover = image;
                try
                {
                    if (IsHandleCreated)
                    {
                        BeginInvoke(new Action(() =>
                        {
                            gameGrid.Invalidate(true);
                            if (SelectedGame == game) UpdateDetail();
                        }));
                    }
                }
                catch { }
            });
        }

        private CardPanel BuildDetailCard()
        {
            CardPanel card = NewCard();

            detailHint = new Label
            {
                Text = "Select a game to see its achievements or remove it. Double-click a game to open it straight away.",
                Font = Theme.Body,
                ForeColor = Theme.Muted,
                BackColor = Theme.Surface
            };
            detailAvatar = new AvatarBox { Size = new Size(124, 58), Backdrop = Theme.Surface };
            detailName = new Label { Font = Theme.Heading, ForeColor = Theme.Text, BackColor = Theme.Surface, AutoEllipsis = true };
            detailId = new Label { Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Theme.Surface, AutoEllipsis = true };

            viewButton = new FlatButton { Text = "View achievements", Kind = ButtonKind.Primary, Height = 36 };
            viewButton.Click += (s, e) => OpenDetails();

            removeButton = new FlatButton { Text = "Remove from tracker", Kind = ButtonKind.DangerGhost, Height = 36 };
            removeButton.Click += (s, e) => RemoveSelected();

            healthButton = new FlatButton { Text = "Check game health", Kind = ButtonKind.Secondary, Height = 36 };
            healthButton.Click += (s, e) =>
            {
                TrackedGame? selected = SelectedGame;
                if (selected == null) return;
                using (GameHealthWindow window = new GameHealthWindow(this, selected))
                    window.ShowDialog(this);
                HealthDigest.Request();
            };

            notificationSettingsButton = new FlatButton { Text = "Notification settings", Kind = ButtonKind.Secondary, Height = 36 };
            notificationSettingsButton.Click += (s, e) =>
            {
                TrackedGame? selected = SelectedGame;
                if (selected == null) return;
                using (GameNotificationSettingsWindow window = new GameNotificationSettingsWindow(selected))
                {
                    if (window.ShowDialog(this) == DialogResult.OK)
                    {
                        selected.NormalizeNotificationSettings();
                        SaveGames();
                    }
                }
            };

            savesCaption = MakeLabel("Game saves", Theme.Small, Theme.Muted, Theme.Surface);
            savesStatus = new Label { Font = Theme.Small, ForeColor = Theme.TextDim, BackColor = Theme.Surface, AutoEllipsis = true };

            findSavesButton = new FlatButton { Text = "Find saves", Kind = ButtonKind.Secondary, Height = 34 };
            findSavesButton.Click += async (s, e) => await FindSavesAsync();

            addFolderButton = new FlatButton { Text = "Add folder", Kind = ButtonKind.Secondary, Height = 34 };
            addFolderButton.Click += (s, e) => AddSaveFolder();

            clearFoldersButton = new FlatButton { Text = "Clear", Kind = ButtonKind.DangerGhost, Height = 34 };
            clearFoldersButton.Click += (s, e) =>
            {
                TrackedGame? game = SelectedGame;
                if (game == null || game.SavePaths.Count == 0) return;
                game.SavePaths.Clear();
                SaveGames();
                UpdateDetail();
            };

            card.Controls.Add(detailHint);
            card.Controls.Add(detailAvatar);
            card.Controls.Add(detailName);
            card.Controls.Add(detailId);
            card.Controls.Add(viewButton);
            card.Controls.Add(removeButton);
            card.Controls.Add(healthButton);
            card.Controls.Add(notificationSettingsButton);
            card.Controls.Add(savesCaption);
            card.Controls.Add(savesStatus);
            card.Controls.Add(findSavesButton);
            card.Controls.Add(addFolderButton);
            card.Controls.Add(clearFoldersButton);

            card.Resize += (s, e) =>
            {
                int w = card.Width - 40;
                detailHint.SetBounds(20, 20, w, 80);
                detailAvatar.Location = new Point(20, 20);
                detailName.SetBounds(160, 24, Math.Max(10, w - 140), 24);
                detailId.SetBounds(160, 50, Math.Max(10, w - 140), 20);
                viewButton.SetBounds(20, 92, w, 36);
                removeButton.SetBounds(20, 134, w, 36);
                healthButton.SetBounds(20, 176, w, 36);
                notificationSettingsButton.SetBounds(20, 218, w, 36);
                savesCaption.Location = new Point(20, 266);
                savesStatus.SetBounds(20, 286, w, 32);
                findSavesButton.SetBounds(20, 324, 104, 34);
                addFolderButton.SetBounds(132, 324, 104, 34);
                clearFoldersButton.SetBounds(244, 324, 64, 34);
            };
            return card;
        }

        // ---- game saves (per game)

        private async Task FindSavesAsync()
        {
            TrackedGame? game = SelectedGame;
            if (game == null) return;

            findSavesButton.Enabled = false;
            savesStatus.ForeColor = Theme.Muted;
            savesStatus.Text = SaveLocator.Get(game.AppId) == null
                ? "Looking it up. The first time this downloads an 18 MB database..."
                : "Looking it up...";

            bool ok = await SaveLocator.ResolveAsync(new[] { game.AppId });
            findSavesButton.Enabled = true;
            if (IsDisposed) return;

            if (!ok)
            {
                savesStatus.Text = "Couldn't reach the save database. Check your connection.";
                return;
            }
            if (SelectedGame == game) UpdateDetail();
        }

        private void AddSaveFolder()
        {
            TrackedGame? game = SelectedGame;
            if (game == null) return;

            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Choose the folder where " + game.Name + " keeps its save files";
                dialog.UseDescriptionForTitle = true;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                if (!game.SavePaths.Contains(dialog.SelectedPath, StringComparer.OrdinalIgnoreCase))
                {
                    game.SavePaths.Add(dialog.SelectedPath);
                    SaveGames();
                }
            }
            UpdateDetail();
        }

        private void UpdateSavesStatus(TrackedGame game)
        {
            List<string> found = SaveLocator.ExistingPaths(game);
            SaveInfo? info = SaveLocator.Get(game.AppId);

            if (found.Count > 0)
            {
                savesStatus.Text = (found.Count == 1 ? "1 save location found: " : found.Count + " save locations found: ") + found[0];
                savesStatus.ForeColor = Theme.TextDim;
            }
            else if (info == null)
            {
                savesStatus.Text = "Not looked up yet. Press Find saves.";
                savesStatus.ForeColor = Theme.Muted;
            }
            else if (info.Patterns.Count == 0)
            {
                savesStatus.Text = "No known save location for this game. Use Add folder.";
                savesStatus.ForeColor = Theme.Muted;
            }
            else
            {
                savesStatus.Text = "Known location isn't on this PC yet. Play the game once, or use Add folder.";
                savesStatus.ForeColor = Theme.Muted;
            }
            clearFoldersButton.Visible = game.SavePaths.Count > 0;
        }

        // Where the game is installed: the folder inside ...\steamapps\common if there is one, else the exe's folder.
        private static string GuessInstallDir(string exePath)
        {
            const string marker = "\\steamapps\\common\\";
            int i = exePath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i >= 0)
            {
                string rest = exePath.Substring(i + marker.Length);
                int slash = rest.IndexOf('\\');
                if (slash > 0) return exePath.Substring(0, i + marker.Length + slash);
            }
            return Path.GetDirectoryName(exePath) ?? "";
        }

        private TrackedGame? SelectedGame => gameList.SelectedItem as TrackedGame;

        private void UpdateDetail()
        {
            TrackedGame? game = SelectedGame;
            bool has = game != null;
            detailHint.Visible = !has;
            detailAvatar.Visible = has;
            detailName.Visible = has;
            detailId.Visible = has;
            viewButton.Visible = has;
            removeButton.Visible = has;
            healthButton.Visible = has;
            healthButton.Text = game != null && HealthDigest.HasProblem(game.AppId) ? "Fix tracking problem" : "Check game health";
            notificationSettingsButton.Visible = has;
            savesCaption.Visible = has;
            savesStatus.Visible = has;
            findSavesButton.Visible = has;
            addFolderButton.Visible = has;
            if (!has) clearFoldersButton.Visible = false;

            if (game != null)
            {
                detailName.Text = game.Name;
                detailId.Text = "ID " + game.AppId +
                    (Program.GetProgress(game.AppId, out int detailUnlocked, out int detailTotal) ? "  ·  " + detailUnlocked + " of " + detailTotal : "");
                detailAvatar.GameName = game.Name;
                detailAvatar.Seed = game.AppId;
                detailAvatar.Cover = game.Cover;
                detailAvatar.Invalidate();
                UpdateSavesStatus(game);
            }
        }

        private sealed class LibraryGameTile : Control
        {
            private bool hovered;
            private bool selected;

            public TrackedGame Game { get; }

            public bool Selected
            {
                get => selected;
                set
                {
                    if (selected == value) return;
                    selected = value;
                    Invalidate();
                }
            }

            public LibraryGameTile(TrackedGame game)
            {
                Game = game;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                         ControlStyles.Selectable | ControlStyles.StandardClick |
                         ControlStyles.StandardDoubleClick, true);
                Size = new Size(260, 192);
                Margin = new Padding(6);
                Cursor = Cursors.Hand;
                TabStop = true;
                AccessibleName = game.Name;
                AccessibleDescription = "Select " + game.Name + " to see its achievements and game health.";
                AccessibleRole = AccessibleRole.ListItem;
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                hovered = true;
                Invalidate();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                hovered = false;
                Invalidate();
                base.OnMouseLeave(e);
            }

            protected override void OnGotFocus(EventArgs e)
            {
                Invalidate();
                base.OnGotFocus(e);
            }

            protected override void OnLostFocus(EventArgs e)
            {
                Invalidate();
                base.OnLostFocus(e);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) Focus();
                base.OnMouseDown(e);
            }

            protected override void OnKeyUp(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
                {
                    OnClick(EventArgs.Empty);
                    e.Handled = true;
                }
                base.OnKeyUp(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Theme.Surface);
                Theme.Smooth(g);

                Rectangle card = new Rectangle(1, 1, Width - 3, Height - 3);
                using (System.Drawing.Drawing2D.GraphicsPath path = Theme.RoundedRect(card, 12f))
                using (SolidBrush fill = new SolidBrush(hovered || selected ? Theme.Hover : Theme.Raised))
                using (Pen border = new Pen(selected ? Theme.Accent : Focused ? Theme.AccentHover : hovered ? Theme.Blend(Theme.Border, Theme.Accent, 0.55f) : Theme.Border, selected ? 2f : 1f))
                {
                    g.FillPath(fill, path);
                    g.DrawPath(border, path);
                }

                int coverHeight = Math.Min(112, Math.Max(86, (int)((Width - 16) * 0.4f)));
                Rectangle cover = new Rectangle(8, 8, Math.Max(1, Width - 16), coverHeight);
                Theme.DrawCover(g, cover, Game.Cover, Game.Name, Game.AppId, 8f);

                // red mark when Game Health found a tracking or file problem
                if (HealthDigest.HasProblem(Game.AppId))
                {
                    Rectangle mark = new Rectangle(cover.X + 8, cover.Y + 8, 22, 22);
                    using (SolidBrush markFill = new SolidBrush(Theme.Danger))
                        g.FillEllipse(markFill, mark);
                    Theme.DrawText(g, "!", Theme.BodyStrong, Color.White, mark,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }

                // soft shade at the bottom of the cover so it blends into the card
                Rectangle shade = new Rectangle(cover.X, cover.Bottom - cover.Height / 2, cover.Width, cover.Height / 2);
                using (System.Drawing.Drawing2D.GraphicsPath coverPath = Theme.RoundedRect(cover, 8f))
                using (System.Drawing.Drawing2D.LinearGradientBrush shadeBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
                    new Rectangle(shade.X, shade.Y - 1, shade.Width, shade.Height + 2),
                    Color.FromArgb(0, 12, 18, 30), Color.FromArgb(150, 12, 18, 30), 90f))
                {
                    g.SetClip(coverPath);
                    g.FillRectangle(shadeBrush, shade);
                    g.ResetClip();
                }

                int textY = cover.Bottom + 8;
                bool hasProgress = Program.GetProgress(Game.AppId, out int unlocked, out int total) && total > 0;
                if (hasProgress && unlocked >= total)
                {
                    // "Complete" badge on the cover of a 100% game
                    Rectangle badge = new Rectangle(cover.Right - 80, cover.Y + 8, 72, 22);
                    using (System.Drawing.Drawing2D.GraphicsPath badgePath = Theme.RoundedRect(badge, 11f))
                    using (SolidBrush badgeFill = new SolidBrush(Theme.Good))
                        g.FillPath(badgeFill, badgePath);
                    Theme.DrawText(g, "Complete", Theme.Small, Theme.OnAccent, badge,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
                if (hasProgress)
                {
                    bool complete = unlocked >= total;
                    int percent = complete ? 100 : (int)Math.Floor(unlocked * 100.0 / total);
                    Color progressColor = complete ? Theme.Good : Theme.Accent;
                    Theme.DrawText(g, Game.Name, Theme.BodyStrong, Theme.Text, new Rectangle(12, textY, Math.Max(20, Width - 76), 20));
                    Theme.DrawText(g, percent + "%", Theme.Small, complete ? Theme.Good : Theme.TextDim,
                        new Rectangle(Width - 60, textY, 44, 20), TextFormatFlags.Right);
                    int playSeconds = SessionTracker.TotalSeconds(Game.AppId);
                    string progressText = unlocked + " of " + total + " achievements" +
                        (playSeconds >= 60 ? "  ·  " + SessionTracker.FormatPlayTime(playSeconds) : "");
                    Theme.DrawText(g, progressText, Theme.Small, Theme.Muted,
                        new Rectangle(12, textY + 22, Width - 24, 16));

                    RectangleF track = new RectangleF(12, Height - 13, Math.Max(10, Width - 24), 4);
                    using (System.Drawing.Drawing2D.GraphicsPath trackPath = Theme.RoundedRect(track, 2f))
                    using (SolidBrush trackBrush = new SolidBrush(Theme.Border))
                        g.FillPath(trackBrush, trackPath);
                    if (unlocked > 0)
                    {
                        RectangleF fillRect = new RectangleF(track.X, track.Y,
                            Math.Max(4f, track.Width * Math.Min(unlocked, total) / total), track.Height);
                        using (System.Drawing.Drawing2D.GraphicsPath fillPath = Theme.RoundedRect(fillRect, 2f))
                        using (SolidBrush fillBrush = new SolidBrush(progressColor))
                            g.FillPath(fillBrush, fillPath);
                    }
                }
                else
                {
                    Theme.DrawText(g, Game.Name, Theme.BodyStrong, Theme.Text, new Rectangle(12, textY, Width - 24, 20));
                    Theme.DrawText(g, "App ID " + Game.AppId, Theme.Small, Theme.Muted,
                        new Rectangle(12, textY + 22, Width - 24, 16));
                }

                if (Focused && ShowFocusCues)
                {
                    using (System.Drawing.Drawing2D.GraphicsPath focusPath = Theme.RoundedRect(new Rectangle(4, 4, Width - 9, Height - 9), 10f))
                    using (Pen focusPen = new Pen(Theme.AccentHover, 1f))
                        g.DrawPath(focusPen, focusPath);
                }
            }
        }

        private void RefreshGameTiles(List<TrackedGame> visibleGames)
        {
            gameGrid.SuspendLayout();
            foreach (LibraryGameTile tile in gameTiles)
            {
                gameGrid.Controls.Remove(tile);
                tile.Dispose();
            }
            gameTiles.Clear();

            for (int i = 0; i < visibleGames.Count; i++)
            {
                int index = i;
                LibraryGameTile tile = new LibraryGameTile(visibleGames[i]);
                tile.Click += (s, e) => gameList.SelectedIndex = index;
                tile.DoubleClick += (s, e) =>
                {
                    gameList.SelectedIndex = index;
                    OpenDetails();
                };
                gameTiles.Add(tile);
                gameGrid.Controls.Add(tile);
            }

            gameGrid.ResumeLayout(true);
            ResizeGameTiles();
            UpdateGameTileSelection();
        }

        private void ResizeGameTiles()
        {
            if (gameGrid == null || gameGrid.IsDisposed) return;

            const int tileMargin = 6;
            const int minimumTileWidth = 250;
            int availableWidth = Math.Max(1, gameGrid.ClientSize.Width - gameGrid.Padding.Horizontal);
            int columns = Math.Max(1, (availableWidth + tileMargin * 2) / (minimumTileWidth + tileMargin * 2));
            int tileWidth = Math.Max(210, (availableWidth - columns * tileMargin * 2) / columns);
            foreach (LibraryGameTile tile in gameTiles)
            {
                tile.Width = tileWidth;
                tile.Height = 192;
            }
        }

        private void UpdateGameTileSelection()
        {
            if (gameTiles == null) return;
            TrackedGame? selected = SelectedGame;
            foreach (LibraryGameTile tile in gameTiles)
                tile.Selected = ReferenceEquals(tile.Game, selected);
        }

        private void RefreshGameListUI(string? selectAppId = null)
        {
            string? selectedAppId = selectAppId ?? SelectedGame?.AppId;
            string search = gameSearchInput?.Value.Trim() ?? "";
            List<TrackedGame> visibleGames = string.IsNullOrEmpty(search)
                ? games
                : games.Where(game =>
                    game.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    game.AppId.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

            gameList.BeginUpdate();
            gameList.Items.Clear();
            foreach (TrackedGame game in visibleGames) gameList.Items.Add(game);
            gameList.EndUpdate();

            gameCountLabel.Text = games.Count == visibleGames.Count
                ? games.Count + (games.Count == 1 ? " game" : " games")
                : visibleGames.Count + " of " + games.Count + " games";
            emptyLabel.Text = games.Count == 0
                ? "Your library is empty.\nAdd a game on the right, or detect it from its .exe."
                : "No games match \"" + search + "\".\nTry another name or App ID.";
            emptyLabel.Visible = visibleGames.Count == 0;
            subtitleLabel.Text = games.Count == 0 ? "No games tracked yet"
                : games.Count == 1 ? "Watching 1 game"
                : "Watching " + games.Count + " games";

            if (selectedAppId != null)
            {
                int idx = visibleGames.FindIndex(g => g.AppId == selectedAppId);
                if (idx >= 0) gameList.SelectedIndex = idx;
            }
            else if (visibleGames.Count > 0)
            {
                gameList.SelectedIndex = 0;
            }

            RefreshGameTiles(visibleGames);
            UpdateDetail();
            UpdateLibraryHero();
        }

        // Totals for the banner on top of the Library.
        private void UpdateLibraryHero()
        {
            if (libraryHero == null) return;
            int unlocked = 0, total = 0, perfect = 0, withData = 0, playSeconds = 0;
            double percentSum = 0;
            foreach (TrackedGame game in games.ToList())
            {
                playSeconds += SessionTracker.TotalSeconds(game.AppId);
                if (!Program.GetProgress(game.AppId, out int u, out int t) || t <= 0) continue;
                unlocked += u;
                total += t;
                withData++;
                percentSum += 100.0 * u / t;
                if (u >= t) perfect++;
            }
            libraryHero.SetStats(unlocked, total, games.Count, perfect,
                withData > 0 ? (int)Math.Round(percentSum / withData) : 0, playSeconds);
            libraryHero.Visible = games.Count > 0;
        }

        private void OpenDetails()
        {
            TrackedGame? game = SelectedGame;
            if (game == null) return;
            using (GameDetailsWindow details = new GameDetailsWindow(game, SavedApiKey))
            {
                details.ShowDialog(this);
            }
        }

        private void RemoveSelected()
        {
            TrackedGame? game = SelectedGame;
            if (game == null) return;
            if (MessageBox.Show("Stop tracking \"" + game.Name + "\"?", "Remove game", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            games.RemoveAll(g => g.AppId == game.AppId);
            SaveGames();
            RefreshGameListUI();
            Program.UpdateWatchers(games);
        }

        private void AddGame()
        {
            string name = nameInput.Value.Trim();
            string id = appIdInput.Value.Trim();

            if (name.Length == 0) { nameInput.Inner.Focus(); return; }
            if (id.Length == 0) { appIdInput.Inner.Focus(); return; }
            if (!id.All(char.IsDigit))
            {
                MessageBox.Show("The Steam App ID should be a number, for example 367520.", "Check the App ID", MessageBoxButtons.OK, MessageBoxIcon.Information);
                appIdInput.Inner.Focus();
                return;
            }
            if (games.Any(g => g.AppId == id))
            {
                MessageBox.Show("That game is already being tracked.", "Already added", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            TrackedGame newGame = new TrackedGame { Name = name, AppId = id, InstallDir = pendingInstallDir };
            pendingInstallDir = "";
            games.Add(newGame);
            SaveGames();
            RefreshGameListUI(id);
            LoadCoverInBackground(newGame);
            lastAutoName = "";
            SetLookupHint("", Theme.Muted);
            nameInput.Value = "";
            appIdInput.Value = "";
            Program.UpdateWatchers(games);
            Program.TriggerDataDownload(games, SavedApiKey);
        }

        // Used by Smart Find: adds several games at once.
        public void AddFoundGames(IEnumerable<(string Name, string AppId)> found)
        {
            string? lastId = null;
            foreach (var item in found)
            {
                if (item.AppId.Length == 0 || games.Any(g => g.AppId == item.AppId)) continue;
                TrackedGame newGame = new TrackedGame { Name = item.Name, AppId = item.AppId };
                games.Add(newGame);
                LoadCoverInBackground(newGame);
                lastId = item.AppId;
            }
            if (lastId == null) return;
            SaveGames();
            RefreshGameListUI(lastId);
            Program.UpdateWatchers(games);
            Program.TriggerDataDownload(games, SavedApiKey);
        }

        private void AutoDetect(FlatButton button)
        {
            using (OpenFileDialog ofd = new OpenFileDialog() { Filter = "Game Executable (*.exe)|*.exe", Title = "Select the game's .exe", RestoreDirectory = true })
            {
                if (ofd.ShowDialog() != DialogResult.OK) return;

                string gameFolder = Path.GetDirectoryName(ofd.FileName) ?? "";
                string potentialName = Path.GetFileNameWithoutExtension(ofd.FileName);
                string? detectedAppId = null;

                string[] filesToScan = { "steam_appid.txt", "steam_emu.ini", "FLT.ini", "tenoke.ini", "OnlineFix.ini" };

                try
                {
                    foreach (string file in Directory.EnumerateFiles(gameFolder, "*.*", SearchOption.AllDirectories))
                    {
                        string fileName = Path.GetFileName(file);
                        if (filesToScan.Contains(fileName, StringComparer.OrdinalIgnoreCase))
                        {
                            string content = File.ReadAllText(file);
                            if (fileName.Equals("steam_appid.txt", StringComparison.OrdinalIgnoreCase)) detectedAppId = content.Trim();
                            else
                            {
                                var match = Regex.Match(content, @"AppId\s*=\s*(\d+)", RegexOptions.IgnoreCase);
                                if (!match.Success) match = Regex.Match(content, @"SteamAppId\s*=\s*(\d+)", RegexOptions.IgnoreCase);
                                if (match.Success) detectedAppId = match.Groups[1].Value;
                            }
                            if (!string.IsNullOrEmpty(detectedAppId)) break;
                        }
                    }
                }
                catch { }

                if (!string.IsNullOrEmpty(detectedAppId))
                {
                    pendingInstallDir = GuessInstallDir(ofd.FileName);
                    nameInput.Value = potentialName;
                    lastAutoName = potentialName;   // a guess: the real name from Steam may replace it
                    appIdInput.Value = detectedAppId;
                    FlashText(button, "App ID found");
                    nameInput.Inner.Focus();
                }
                else
                {
                    MessageBox.Show("Could not find a configuration file with an App ID next to that game.", "Detection failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        // ------------------------------------------------------------------ activity page

        private Panel BuildActivityPage()
        {
            Panel page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Base };
            CardPanel card = NewCard();

            Label title = MakeLabel("Recent unlocks", Theme.Heading, Theme.Text, Theme.Surface);
            activitySummary = MakeLabel("", Theme.Small, Theme.Muted, Theme.Surface);

            activityList = new RowListBox { ItemHeight = 64 };
            activityList.DrawItem += ActivityList_DrawItem;
            activityList.DoubleClick += (s, e) => OpenSelectedScreenshot();

            activityEmpty = new Label
            {
                Text = "Nothing here yet.\nUnlock an achievement in a tracked game and it shows up here.",
                Font = Theme.Body,
                ForeColor = Theme.Muted,
                BackColor = Theme.Surface,
                TextAlign = ContentAlignment.MiddleCenter
            };

            Label shotLabel = MakeLabel("Screenshot on unlock", Theme.Body, Theme.Text, Theme.Surface);
            ToggleSwitch shotToggle = new ToggleSwitch { Checked = AppSettings.Current.ScreenshotOnUnlock };
            shotToggle.CheckedChanged += (s, e) =>
            {
                AppSettings.Current.ScreenshotOnUnlock = shotToggle.Checked;
                AppSettings.Save();
            };

            FlatButton folderButton = new FlatButton { Text = "Open screenshots", Kind = ButtonKind.Secondary, Height = 34 };
            folderButton.Click += (s, e) =>
            {
                try
                {
                    Directory.CreateDirectory(ScreenshotService.FolderPath);
                    Process.Start(new ProcessStartInfo { FileName = ScreenshotService.FolderPath, UseShellExecute = true });
                }
                catch { }
            };

            tileWeek = new StatTile { Caption = "Unlocks this week" };
            tileRarest = new StatTile { Caption = "Rarest unlock" };
            tileTopGame = new StatTile { Caption = "Most active game" };
            tileStreak = new StatTile { Caption = "Daily streak" };

            FlatButton exportButton = new FlatButton { Text = "Export CSV", Kind = ButtonKind.Secondary, Height = 34 };
            exportButton.Click += (s, e) =>
            {
                List<UnlockEntry> entries = UnlockHistory.Snapshot();
                if (entries.Count == 0) { FlashText(exportButton, "Nothing yet"); return; }

                using (SaveFileDialog dialog = new SaveFileDialog())
                {
                    dialog.Title = "Export unlock history";
                    dialog.Filter = "CSV file (*.csv)|*.csv";
                    dialog.FileName = "unlock_history_" + DateTime.Now.ToString("yyyy-MM-dd") + ".csv";
                    dialog.RestoreDirectory = true;
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;

                    try
                    {
                        HistoryExport.WriteCsv(entries, dialog.FileName);
                        FlashText(exportButton, "Saved");
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show("Couldn't save the file: " + ex.Message, "Export", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            };

            FlatButton clearButton = new FlatButton { Text = "Clear", Kind = ButtonKind.DangerGhost, Height = 34 };
            clearButton.Click += (s, e) =>
            {
                if (UnlockHistory.Snapshot().Count == 0) return;
                if (MessageBox.Show("Clear the unlock history? Your screenshots are not deleted.", "Clear history",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    UnlockHistory.Clear();
                }
            };

            card.Controls.Add(title);
            card.Controls.Add(activitySummary);
            card.Controls.Add(shotLabel);
            card.Controls.Add(shotToggle);
            card.Controls.Add(folderButton);
            card.Controls.Add(exportButton);
            card.Controls.Add(clearButton);
            card.Controls.Add(tileWeek);
            card.Controls.Add(tileRarest);
            card.Controls.Add(tileTopGame);
            card.Controls.Add(tileStreak);
            card.Controls.Add(activityList);
            card.Controls.Add(activityEmpty);
            activityEmpty.BringToFront();

            card.Resize += (s, e) =>
            {
                title.Location = new Point(20, 14);
                activitySummary.Location = new Point(20, 40);

                clearButton.SetBounds(card.Width - 20 - 72, 14, 72, 34);
                exportButton.SetBounds(clearButton.Left - 8 - 100, 14, 100, 34);
                folderButton.SetBounds(exportButton.Left - 8 - 150, 14, 150, 34);
                shotToggle.Location = new Point(folderButton.Left - 16 - shotToggle.Width, 19);
                shotLabel.Location = new Point(shotToggle.Left - 10 - shotLabel.Width, 20);

                // four stat tiles in a row under the header
                int tileGap = 12;
                int tileWidth = Math.Max(80, (card.Width - 40 - tileGap * 3) / 4);
                StatTile[] tiles = { tileWeek, tileRarest, tileTopGame, tileStreak };
                for (int i = 0; i < tiles.Length; i++) tiles[i].SetBounds(20 + i * (tileWidth + tileGap), 66, tileWidth, 84);

                activityList.SetBounds(10, 162, card.Width - 20, Math.Max(10, card.Height - 172));
                activityEmpty.SetBounds(30, 162, Math.Max(10, card.Width - 60), Math.Max(10, card.Height - 172));
            };

            page.Controls.Add(card);
            return page;
        }

        private void RefreshActivity()
        {
            List<UnlockEntry> entries = UnlockHistory.Snapshot();

            activityList.BeginUpdate();
            activityList.Items.Clear();
            foreach (UnlockEntry entry in entries) activityList.Items.Add(entry);
            activityList.EndUpdate();

            activityEmpty.Visible = entries.Count == 0;
            activitySummary.Text = entries.Count == 0
                ? "No unlocks recorded yet"
                : entries.Count + (entries.Count == 1 ? " unlock" : " unlocks") + " recorded since the history started";

            HistoryStatsResult stats = HistoryStats.Compute(entries, DateTime.Now);

            tileWeek.SetValue(stats.ThisWeek.ToString(), stats.Total + " in total");

            if (stats.Rarest != null && stats.Rarest.Percent.HasValue)
                tileRarest.SetValue(Rarity.FormatPercent(stats.Rarest.Percent.Value), stats.Rarest.Name + ", " + stats.Rarest.GameName, Theme.Accent);
            else
                tileRarest.SetValue("-", "No rarity data yet");

            if (stats.TopGameCount > 0)
                tileTopGame.SetValue(stats.TopGame, stats.TopGameCount + (stats.TopGameCount == 1 ? " unlock" : " unlocks"));
            else
                tileTopGame.SetValue("-", "");

            string streakText = stats.CurrentStreak + (stats.CurrentStreak == 1 ? " day" : " days");
            tileStreak.SetValue(stats.CurrentStreak > 0 ? streakText : "0 days", "Longest: " + stats.LongestStreak + (stats.LongestStreak == 1 ? " day" : " days"));
        }

        private void ActivityList_DrawItem(object? sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= activityList.Items.Count) return;
            UnlockEntry? entry = activityList.Items[e.Index] as UnlockEntry;
            if (entry == null) return;

            Graphics g = e.Graphics;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            bool hover = activityList.HoverIndex == e.Index;
            Rectangle r = new Rectangle(e.Bounds.X + 2, e.Bounds.Y + 3, e.Bounds.Width - 4, e.Bounds.Height - 6);

            using (System.Drawing.Drawing2D.GraphicsPath path = Theme.RoundedRect(r, 12f))
            {
                if (selected || hover)
                {
                    using (SolidBrush fill = new SolidBrush(selected ? Theme.Hover : Theme.Raised)) g.FillPath(fill, path);
                }
                if (selected)
                {
                    using (Pen pen = new Pen(Theme.Accent, 1.5f)) g.DrawPath(pen, path);
                }
            }

            Image? cover = games.FirstOrDefault(game => game.AppId == entry.AppId)?.Cover;
            Theme.DrawCover(g, new Rectangle(r.X + 10, r.Y + (r.Height - 42) / 2, 90, 42), cover, entry.GameName, entry.AppId, 8f);

            int rightWidth = 190;
            int textWidth = Math.Max(40, r.Width - 114 - rightWidth - 16);
            Theme.DrawText(g, entry.Name, Theme.BodyStrong, Theme.Text, new Rectangle(r.X + 114, r.Y + 10, textWidth, 22));
            Theme.DrawText(g, entry.GameName + ", " + TimeAgo(entry.TimeUtc), Theme.Small, Theme.Muted, new Rectangle(r.X + 114, r.Y + 32, textWidth, 18));

            Rectangle rightRect = new Rectangle(r.Right - rightWidth - 14, r.Y + 10, rightWidth, 20);
            if (entry.Percent.HasValue)
            {
                double percent = entry.Percent.Value;
                Theme.DrawText(g, Rarity.Label(percent), Theme.Small, Rarity.IsHighlighted(percent) ? Theme.Accent : Theme.Muted, rightRect, TextFormatFlags.Right);
            }
            if (!string.IsNullOrEmpty(entry.Screenshot))
            {
                Theme.DrawText(g, "Screenshot saved", Theme.Small, Theme.TextDim, new Rectangle(rightRect.X, r.Y + 32, rightRect.Width, 18), TextFormatFlags.Right);
            }
        }

        private void OpenSelectedScreenshot()
        {
            UnlockEntry? entry = activityList.SelectedItem as UnlockEntry;
            if (entry == null || string.IsNullOrEmpty(entry.Screenshot)) return;
            try
            {
                if (File.Exists(entry.Screenshot))
                    Process.Start(new ProcessStartInfo { FileName = entry.Screenshot, UseShellExecute = true });
                else
                    MessageBox.Show("That screenshot has been moved or deleted.", "Screenshot", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch { }
        }

        private static string TimeAgo(DateTime utc)
        {
            TimeSpan age = DateTime.UtcNow - utc;
            if (age.TotalMinutes < 1) return "just now";
            if (age.TotalMinutes < 60) return (int)age.TotalMinutes + " min ago";
            if (age.TotalHours < 24) return (int)age.TotalHours + (age.TotalHours < 2 ? " hour ago" : " hours ago");
            if (age.TotalDays < 7) return (int)age.TotalDays + (age.TotalDays < 2 ? " day ago" : " days ago");
            return utc.ToLocalTime().ToString("d MMM yyyy");
        }

        // ------------------------------------------------------------------ backup page

        private Panel BuildBackupPage()
        {
            Panel page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Base };
            CardPanel card = NewCard();
            AppSettings settings = AppSettings.Current;

            Label title = MakeLabel("Back up your progress", Theme.Heading, Theme.Text, Theme.Surface);
            Label intro = new Label
            {
                Text = "Saves a zip with your game saves, achievement files, unlock history and game list into a folder you choose. " +
                       "Pick a folder inside Google Drive (install Google Drive for desktop), OneDrive or Dropbox, " +
                       "and that app uploads each backup to the cloud for you. Your Steam API key is never included.",
                Font = Theme.Body,
                ForeColor = Theme.TextDim,
                BackColor = Theme.Surface
            };

            Label folderCaption = MakeLabel("Backup folder", Theme.Small, Theme.Muted, Theme.Surface);
            ModernTextBox folderBox = new ModernTextBox { PlaceholderText = "No folder chosen yet" };
            folderBox.Inner.ReadOnly = true;
            folderBox.Inner.BackColor = Theme.Raised;
            folderBox.Value = settings.BackupFolder;

            FlatButton chooseButton = new FlatButton { Text = "Choose folder", Kind = ButtonKind.Secondary };
            chooseButton.Click += (s, e) =>
            {
                using (FolderBrowserDialog dialog = new FolderBrowserDialog())
                {
                    dialog.Description = "Choose where the backups are saved";
                    dialog.UseDescriptionForTitle = true;
                    dialog.ShowNewFolderButton = true;
                    if (!string.IsNullOrEmpty(AppSettings.Current.BackupFolder)) dialog.SelectedPath = AppSettings.Current.BackupFolder;
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;

                    AppSettings.Current.BackupFolder = dialog.SelectedPath;
                    AppSettings.Save();
                    folderBox.Value = dialog.SelectedPath;
                }
            };

            Label autoLabel = MakeLabel("Back up automatically", Theme.Body, Theme.Text, Theme.Surface);
            Label autoHint = MakeLabel("30 seconds after an unlock (at most every 10 minutes), and once a day at startup", Theme.Small, Theme.Muted, Theme.Surface);
            ToggleSwitch autoToggle = new ToggleSwitch { Checked = settings.AutoBackup };
            autoToggle.CheckedChanged += (s, e) =>
            {
                if (autoToggle.Checked && string.IsNullOrWhiteSpace(AppSettings.Current.BackupFolder))
                {
                    MessageBox.Show("Choose a backup folder first.", "Automatic backup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    autoToggle.Checked = false;   // re-enters this handler
                    return;
                }
                AppSettings.Current.AutoBackup = autoToggle.Checked;
                AppSettings.Save();
            };

            Label savesLabel = MakeLabel("Include game saves", Theme.Body, Theme.Text, Theme.Surface);
            Label savesHint = MakeLabel("Found automatically in a community database. Add a folder per game in the Library if one is missing.", Theme.Small, Theme.Muted, Theme.Surface);
            ToggleSwitch savesToggle = new ToggleSwitch { Checked = settings.IncludeGameSaves };
            savesToggle.CheckedChanged += (s, e) =>
            {
                AppSettings.Current.IncludeGameSaves = savesToggle.Checked;
                AppSettings.Save();
            };

            FlatButton nowButton = new FlatButton { Text = "Back up now", Kind = ButtonKind.Primary };
            nowButton.Click += async (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(AppSettings.Current.BackupFolder))
                {
                    MessageBox.Show("Choose a backup folder first.", "Back up now", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                nowButton.Enabled = false;
                backupStatus.ForeColor = Theme.Muted;
                backupStatus.Text = "Backing up...";
                List<TrackedGame> snapshot = games.ToList();
                await Task.Run(() => BackupService.RunNow(snapshot));
                nowButton.Enabled = true;
                RefreshBackupStatus();
            };

            FlatButton openButton = new FlatButton { Text = "Open backup folder", Kind = ButtonKind.Secondary };
            openButton.Click += (s, e) =>
            {
                try
                {
                    string folder = AppSettings.Current.BackupFolder;
                    if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
                        Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
                }
                catch { }
            };

            FlatButton restoreButton = new FlatButton { Text = "Restore from backup", Kind = ButtonKind.Secondary };
            restoreButton.Click += (s, e) =>
            {
                using (RestoreWindow window = new RestoreWindow(this))
                {
                    window.ShowDialog(this);
                }
            };

            backupStatus = new Label { Font = Theme.Body, ForeColor = Theme.Muted, BackColor = Theme.Surface, AutoEllipsis = true };
            Label included = new Label
            {
                Text = "Included: the save files of your tracked games, their achievement files, your unlock history, game list and settings. " +
                       "Screenshots are not included. The 10 newest backups are kept.",
                Font = Theme.Small,
                ForeColor = Theme.Muted,
                BackColor = Theme.Surface
            };

            card.Controls.Add(title);
            card.Controls.Add(intro);
            card.Controls.Add(folderCaption);
            card.Controls.Add(folderBox);
            card.Controls.Add(chooseButton);
            card.Controls.Add(autoLabel);
            card.Controls.Add(autoHint);
            card.Controls.Add(autoToggle);
            card.Controls.Add(savesLabel);
            card.Controls.Add(savesHint);
            card.Controls.Add(savesToggle);
            card.Controls.Add(nowButton);
            card.Controls.Add(openButton);
            card.Controls.Add(restoreButton);
            card.Controls.Add(backupStatus);
            card.Controls.Add(included);

            card.Resize += (s, e) =>
            {
                int w = Math.Min(card.Width - 40, 780);
                title.Location = new Point(20, 16);
                intro.SetBounds(20, 48, w, 70);

                folderCaption.Location = new Point(20, 130);
                folderBox.SetBounds(20, 152, w - 150 - 8, 38);
                chooseButton.SetBounds(20 + w - 150, 152, 150, 38);

                autoLabel.Location = new Point(20, 216);
                autoHint.Location = new Point(20, 238);
                autoToggle.Location = new Point(20 + w - autoToggle.Width, 220);

                savesLabel.Location = new Point(20, 268);
                savesHint.Location = new Point(20, 290);
                savesToggle.Location = new Point(20 + w - savesToggle.Width, 272);

                nowButton.SetBounds(20, 336, 140, 38);
                openButton.SetBounds(168, 336, 170, 38);
                restoreButton.SetBounds(346, 336, 190, 38);

                backupStatus.SetBounds(20, 392, w, 24);
                included.SetBounds(20, 428, w, 40);
            };

            page.Controls.Add(card);
            return page;
        }

        private void RefreshBackupStatus()
        {
            if (BackupService.LastMessage.Length > 0)
            {
                backupStatus.Text = BackupService.LastMessage;
                backupStatus.ForeColor = BackupService.LastOk ? Theme.Good : Theme.Danger;
            }
            else if (AppSettings.Current.LastBackupUtc.Year > 2000)
            {
                backupStatus.Text = "Last backup: " + AppSettings.Current.LastBackupUtc.ToLocalTime().ToString("d MMM yyyy, HH:mm");
                backupStatus.ForeColor = Theme.Muted;
            }
            else
            {
                backupStatus.Text = "No backup made yet";
                backupStatus.ForeColor = Theme.Muted;
            }
        }

        // ------------------------------------------------------------------ settings page

        // Settings are split into sections (like the category list in Achievement Watcher Next):
        // a list on the left and only the chosen section on the right.
        private int settingsSection;

        private Panel BuildSettingsPage()
        {
            Panel page = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Base };

            string[] names = { "Popups", "OBS recording", "General", "Steam", "Updates and support" };
            Panel[] sections = new Panel[names.Length];

            Panel content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Base };
            sections[0] = BuildSettingsSection(content, (BuildPopupsCard(), 760));
            sections[1] = BuildSettingsSection(content, (BuildObsStepsCard(), 270));
            sections[2] = BuildSettingsSection(content, (BuildGeneralCard(), 244));
            sections[3] = BuildSettingsSection(content, (BuildApiCard(), 140));
            sections[4] = BuildSettingsSection(content, (BuildUpdatesCard(), 216));

            SettingsNav nav = new SettingsNav { Dock = DockStyle.Left, Width = 236, Items = names };
            Panel gap = new Panel { Dock = DockStyle.Left, Width = 16, BackColor = Theme.Base };

            if (settingsSection < 0 || settingsSection >= names.Length) settingsSection = 0;
            for (int i = 0; i < sections.Length; i++) sections[i].Visible = i == settingsSection;
            nav.SelectedChanged += (s, e) =>
            {
                settingsSection = nav.SelectedIndex;
                for (int i = 0; i < sections.Length; i++) sections[i].Visible = i == settingsSection;
            };
            nav.SelectedIndex = settingsSection;

            // Dock order: the control added first is docked last
            page.Controls.Add(content);
            page.Controls.Add(gap);
            page.Controls.Add(nav);
            return page;
        }

        // One section: its cards stacked from the top, no wider than 860 pixels so rows stay readable on big windows.
        private Panel BuildSettingsSection(Panel host, params (CardPanel Card, int Height)[] cards)
        {
            Panel section = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Base };
            for (int i = cards.Length - 1; i >= 0; i--)
            {
                cards[i].Card.Dock = DockStyle.Top;
                cards[i].Card.Height = cards[i].Height;
                section.Controls.Add(cards[i].Card);
                if (i > 0) section.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 16, BackColor = Theme.Base });
            }
            section.Resize += (s, e) =>
            {
                int extra = Math.Max(0, section.ClientSize.Width - 860);
                section.Padding = new Padding(0, 0, extra, 0);
            };
            host.Controls.Add(section);
            return section;
        }

        private CardPanel BuildPopupsCard()
        {
            CardPanel card = NewCard();
            AppSettings settings = AppSettings.Current;

            Label title = MakeLabel("Popups", Theme.Heading, Theme.Text, Theme.Surface);

            Label desktopLabel = MakeLabel("Desktop popup", Theme.Body, Theme.Text, Theme.Surface);
            Label desktopHint = MakeLabel("Appears on your screen while you play", Theme.Small, Theme.Muted, Theme.Surface);
            ToggleSwitch desktopToggle = new ToggleSwitch { Checked = settings.DesktopPopup };
            desktopToggle.CheckedChanged += (s, e) =>
            {
                AppSettings.Current.DesktopPopup = desktopToggle.Checked;
                AppSettings.Save();
            };

            Label obsLabel = MakeLabel("OBS browser overlay", Theme.Body, Theme.Text, Theme.Surface);
            Label obsHint = MakeLabel("Lets OBS record the popup, even with Game Capture", Theme.Small, Theme.Muted, Theme.Surface);
            ToggleSwitch obsToggle = new ToggleSwitch { Checked = settings.ObsOverlay };
            obsToggle.CheckedChanged += (s, e) =>
            {
                AppSettings.Current.ObsOverlay = obsToggle.Checked;
                AppSettings.Save();
                Program.ApplyOverlaySettings();
                if (obsToggle.Checked && !OverlayServer.IsRunning)
                {
                    MessageBox.Show("Could not start the overlay server on port " + AppSettings.Current.ObsPort + ".\n\n" + OverlayServer.LastError,
                        "OBS overlay", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    obsToggle.Checked = false;   // re-enters this handler and updates the status
                    return;
                }
                UpdateStatus();
            };

            Label windowsNotificationLabel = MakeLabel("Windows notification", Theme.Body, Theme.Text, Theme.Surface);
            Label windowsNotificationHint = MakeLabel("Use the native taskbar notification; turn off Desktop popup to use it alone", Theme.Small, Theme.Muted, Theme.Surface);
            ToggleSwitch windowsNotificationToggle = new ToggleSwitch { Checked = settings.NativeWindowsNotifications };
            windowsNotificationToggle.CheckedChanged += (s, e) =>
            {
                AppSettings.Current.NativeWindowsNotifications = windowsNotificationToggle.Checked;
                AppSettings.Save();
            };

            // Where the popup appears (also used by the OBS overlay)
            string[] positionValues = { "top-left", "top-right", "bottom-left", "bottom-right" };
            Label positionLabel = MakeLabel("Position", Theme.Body, Theme.Text, Theme.Surface);
            SegmentedControl positionPicker = new SegmentedControl { Items = new[] { "Top left", "Top right", "Bottom left", "Bottom right" } };
            positionPicker.SelectedIndex = Math.Max(0, Array.IndexOf(positionValues, settings.PopupPosition));
            positionPicker.SelectedChanged += (s, e) =>
            {
                AppSettings.Current.PopupPosition = positionValues[positionPicker.SelectedIndex];
                AppSettings.Save();
            };

            // How long it stays on screen
            int[] durationValues = { 3, 5, 8, 12 };
            Label durationLabel = MakeLabel("Stays on screen", Theme.Body, Theme.Text, Theme.Surface);
            SegmentedControl durationPicker = new SegmentedControl { Items = new[] { "3 seconds", "5 seconds", "8 seconds", "12 seconds" } };
            int durationIndex = Array.IndexOf(durationValues, settings.PopupSeconds);
            durationPicker.SelectedIndex = durationIndex >= 0 ? durationIndex : 1;
            durationPicker.SelectedChanged += (s, e) =>
            {
                AppSettings.Current.PopupSeconds = durationValues[durationPicker.SelectedIndex];
                AppSettings.Save();
            };

            Label volLabel = MakeLabel("Sound volume", Theme.Body, Theme.Text, Theme.Surface);
            Label volValue = new Label
            {
                Text = settings.SoundVolume + "%",
                Font = Theme.Body,
                ForeColor = Theme.Muted,
                BackColor = Theme.Surface,
                TextAlign = ContentAlignment.MiddleRight
            };
            ModernSlider volumeSlider = new ModernSlider { Value = settings.SoundVolume };
            volumeSlider.ValueChanged += (s, e) =>
            {
                AppSettings.Current.SoundVolume = volumeSlider.Value;
                volValue.Text = volumeSlider.Value + "%";
            };
            volumeSlider.ValueCommitted += (s, e) => AppSettings.Save();

            FlatButton testButton = new FlatButton { Text = "Test popup", Kind = ButtonKind.Primary };
            testButton.Click += (s, e) => Program.ShowTestPopup();

            FlatButton copyButton = new FlatButton { Text = "Copy OBS URL", Kind = ButtonKind.Secondary };
            copyButton.Click += (s, e) =>
            {
                try { Clipboard.SetText(OverlayServer.Url(AppSettings.Current.ObsPort)); FlashText(copyButton, "Copied"); }
                catch { FlashText(copyButton, "Couldn't copy"); }
            };

            Label styleLabel = MakeLabel("Global popup style", Theme.Body, Theme.Text, Theme.Surface);
            string[] styleValues = PopupStyles.Ids;
            SegmentedControl stylePicker = new SegmentedControl
            {
                Items = new[] { "Classic", "Steam", "PlayStation", "Xbox", "Minimal" }
            };
            stylePicker.SelectedIndex = Array.IndexOf(styleValues, settings.PopupStyle);
            stylePicker.SelectedChanged += (s, e) =>
            {
                AppSettings.Current.PopupStyle = styleValues[stylePicker.SelectedIndex];
                AppSettings.Save();
            };

            Label progressLabel = MakeLabel("Progress milestones", Theme.Body, Theme.Text, Theme.Surface);
            Label progressHint = MakeLabel("Notify at 25%, 50%, and 75% of a counter goal", Theme.Small, Theme.Muted, Theme.Surface);
            ToggleSwitch progressToggle = new ToggleSwitch { Checked = settings.ProgressNotifications };
            progressToggle.CheckedChanged += (s, e) =>
            {
                AppSettings.Current.ProgressNotifications = progressToggle.Checked;
                AppSettings.Save();
            };

            card.Controls.Add(title);
            card.Controls.Add(desktopLabel);
            card.Controls.Add(desktopHint);
            card.Controls.Add(desktopToggle);
            card.Controls.Add(obsLabel);
            card.Controls.Add(obsHint);
            card.Controls.Add(obsToggle);
            card.Controls.Add(windowsNotificationLabel);
            card.Controls.Add(windowsNotificationHint);
            card.Controls.Add(windowsNotificationToggle);
            card.Controls.Add(positionLabel);
            card.Controls.Add(positionPicker);
            card.Controls.Add(durationLabel);
            card.Controls.Add(durationPicker);
            card.Controls.Add(volLabel);
            card.Controls.Add(volValue);
            card.Controls.Add(volumeSlider);
            card.Controls.Add(progressLabel);
            card.Controls.Add(progressHint);
            card.Controls.Add(progressToggle);
            card.Controls.Add(styleLabel);
            card.Controls.Add(stylePicker);
            card.Controls.Add(testButton);
            card.Controls.Add(copyButton);

            card.Resize += (s, e) =>
            {
                int w = card.Width - 40;
                title.Location = new Point(20, 16);

                desktopLabel.Location = new Point(20, 54);
                desktopHint.Location = new Point(20, 76);
                desktopToggle.Location = new Point(card.Width - 20 - desktopToggle.Width, 58);

                obsLabel.Location = new Point(20, 102);
                obsHint.Location = new Point(20, 124);
                obsToggle.Location = new Point(card.Width - 20 - obsToggle.Width, 106);

                windowsNotificationLabel.Location = new Point(20, 150);
                windowsNotificationHint.Location = new Point(20, 172);
                windowsNotificationToggle.Location = new Point(card.Width - 20 - windowsNotificationToggle.Width, 154);

                positionLabel.Location = new Point(20, 204);
                positionPicker.SetBounds(20, 228, w, 38);

                durationLabel.Location = new Point(20, 280);
                durationPicker.SetBounds(20, 304, w, 38);

                volLabel.Location = new Point(20, 356);
                volValue.SetBounds(card.Width - 20 - 60, 356, 60, 22);
                volumeSlider.SetBounds(20, 382, w, 28);

                progressLabel.Location = new Point(20, 420);
                progressHint.Location = new Point(20, 442);
                progressToggle.Location = new Point(card.Width - 20 - progressToggle.Width, 428);

                styleLabel.Location = new Point(20, 478);
                stylePicker.SetBounds(20, 502, w, 38);

                testButton.SetBounds(20, 554, 120, 38);
                copyButton.SetBounds(148, 554, 140, 38);
            };
            return card;
        }

        private CardPanel BuildApiCard()
        {
            CardPanel card = NewCard();

            Label title = MakeLabel("Steam API key", Theme.Heading, Theme.Text, Theme.Surface);
            Label caption = MakeLabel("Optional: a fallback if Steam's keyless list fails.", Theme.Small, Theme.Muted, Theme.Surface);

            apiInput = new ModernTextBox { PlaceholderText = "Optional API key", UseSystemPasswordChar = true };
            apiInput.Value = SavedApiKey;
            apiInput.Submitted += (s, e) => SaveApiKey(null);

            FlatButton showButton = new FlatButton { Text = "Show", Kind = ButtonKind.Ghost };
            showButton.Click += (s, e) =>
            {
                apiInput.UseSystemPasswordChar = !apiInput.UseSystemPasswordChar;
                showButton.Text = apiInput.UseSystemPasswordChar ? "Show" : "Hide";
            };

            FlatButton saveButton = new FlatButton { Text = "Save", Kind = ButtonKind.Primary };
            saveButton.Click += (s, e) => SaveApiKey(saveButton);

            card.Controls.Add(title);
            card.Controls.Add(caption);
            card.Controls.Add(apiInput);
            card.Controls.Add(showButton);
            card.Controls.Add(saveButton);

            card.Resize += (s, e) =>
            {
                int w = card.Width - 40;
                title.Location = new Point(20, 16);
                caption.Location = new Point(20, 44);
                apiInput.SetBounds(20, 76, Math.Max(40, w - 64 - 84 - 16), 38);
                showButton.SetBounds(20 + w - 84 - 8 - 64, 76, 64, 38);
                saveButton.SetBounds(20 + w - 84, 76, 84, 38);
            };
            return card;
        }

        private CardPanel BuildGeneralCard()
        {
            CardPanel card = NewCard();

            Label title = MakeLabel("General", Theme.Heading, Theme.Text, Theme.Surface);

            Label startLabel = MakeLabel("Start with Windows", Theme.Body, Theme.Text, Theme.Surface);
            Label startHint = MakeLabel("Runs in the tray at login so no unlock is missed", Theme.Small, Theme.Muted, Theme.Surface);
            startupToggle = new ToggleSwitch { Checked = StartupManager.IsEnabled() };
            startupToggle.CheckedChanged += (s, e) =>
            {
                if (updatingStartupToggle) return;
                bool wanted = startupToggle.Checked;
                if (!StartupManager.SetEnabled(wanted, out string error))
                {
                    MessageBox.Show(error, "Start with Windows", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    updatingStartupToggle = true;
                    startupToggle.Checked = !wanted;
                    updatingStartupToggle = false;
                }
            };

            Label milestoneLabel = MakeLabel("Milestone popups", Theme.Body, Theme.Text, Theme.Surface);
            Label milestoneHint = MakeLabel("A special popup at 25, 50, 75 and 100% of a game", Theme.Small, Theme.Muted, Theme.Surface);
            ToggleSwitch milestoneToggle = new ToggleSwitch { Checked = AppSettings.Current.MilestonePopups };
            milestoneToggle.CheckedChanged += (s, e) =>
            {
                AppSettings.Current.MilestonePopups = milestoneToggle.Checked;
                AppSettings.Save();
            };

            Label recapLabel = MakeLabel("Session recap", Theme.Body, Theme.Text, Theme.Surface);
            Label recapHint = MakeLabel("A popup with play time and unlocks when a game closes", Theme.Small, Theme.Muted, Theme.Surface);
            ToggleSwitch recapToggle = new ToggleSwitch { Checked = AppSettings.Current.SessionRecap };
            recapToggle.CheckedChanged += (s, e) =>
            {
                AppSettings.Current.SessionRecap = recapToggle.Checked;
                AppSettings.Save();
            };

            Label closeBackupLabel = MakeLabel("Back up when a game closes", Theme.Body, Theme.Text, Theme.Surface);
            Label closeBackupHint = MakeLabel("Needs automatic backup (Backup tab)", Theme.Small, Theme.Muted, Theme.Surface);
            ToggleSwitch closeBackupToggle = new ToggleSwitch { Checked = AppSettings.Current.BackupWhenGameCloses };
            closeBackupToggle.CheckedChanged += (s, e) =>
            {
                AppSettings.Current.BackupWhenGameCloses = closeBackupToggle.Checked;
                AppSettings.Save();
            };

            card.Controls.Add(title);
            card.Controls.Add(startLabel);
            card.Controls.Add(startHint);
            card.Controls.Add(startupToggle);
            card.Controls.Add(milestoneLabel);
            card.Controls.Add(milestoneHint);
            card.Controls.Add(milestoneToggle);
            card.Controls.Add(recapLabel);
            card.Controls.Add(recapHint);
            card.Controls.Add(recapToggle);
            card.Controls.Add(closeBackupLabel);
            card.Controls.Add(closeBackupHint);
            card.Controls.Add(closeBackupToggle);
            card.Resize += (s, e) =>
            {
                title.Location = new Point(20, 16);
                startLabel.Location = new Point(20, 44);
                startHint.Location = new Point(20, 64);
                startupToggle.Location = new Point(card.Width - 20 - startupToggle.Width, 46);
                milestoneLabel.Location = new Point(20, 92);
                milestoneHint.Location = new Point(20, 112);
                milestoneToggle.Location = new Point(card.Width - 20 - milestoneToggle.Width, 94);
                recapLabel.Location = new Point(20, 140);
                recapHint.Location = new Point(20, 160);
                recapToggle.Location = new Point(card.Width - 20 - recapToggle.Width, 142);
                closeBackupLabel.Location = new Point(20, 188);
                closeBackupHint.Location = new Point(20, 208);
                closeBackupToggle.Location = new Point(card.Width - 20 - closeBackupToggle.Width, 190);
            };
            return card;
        }

        private CardPanel BuildUpdatesCard()
        {
            CardPanel card = NewCard();
            Label title = MakeLabel("Updates and support", Theme.Heading, Theme.Text, Theme.Surface);

            Label updateLabel = MakeLabel("Check for updates", Theme.Body, Theme.Text, Theme.Surface);
            Label updateHint = MakeLabel("Looks on GitHub once a day, version " + UpdateChecker.CurrentText, Theme.Small, Theme.Muted, Theme.Surface);
            ToggleSwitch updateToggle = new ToggleSwitch { Checked = AppSettings.Current.AutoUpdateCheck };
            updateToggle.CheckedChanged += (s, e) =>
            {
                AppSettings.Current.AutoUpdateCheck = updateToggle.Checked;
                AppSettings.Save();
            };
            FlatButton updateButton = new FlatButton { Text = "Check now", Kind = ButtonKind.Secondary };
            updateButton.Click += (s, e) => Program.CheckForUpdatesNow();

            FlatButton diagnosticsButton = new FlatButton
            {
                Text = "Export diagnostics",
                Kind = ButtonKind.Secondary,
                Height = 34
            };
            diagnosticsButton.Click += (s, e) =>
            {
                using (SaveFileDialog dialog = new SaveFileDialog())
                {
                    dialog.Title = "Export diagnostics";
                    dialog.Filter = "Diagnostics archive (*.zip)|*.zip";
                    dialog.FileName = "AchievementTracker_Diagnostics_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".zip";
                    dialog.RestoreDirectory = true;
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;

                    try
                    {
                        DiagnosticsService.Export(dialog.FileName);
                        FlashText(diagnosticsButton, "Exported");
                    }
                    catch (Exception ex)
                    {
                        AppLog.WriteError("diagnostics-export-failed", ex);
                        MessageBox.Show("Couldn't export diagnostics: " + ex.Message, "Export diagnostics",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            };

            Label repairLabel = MakeLabel("Repair center", Theme.Body, Theme.Text, Theme.Surface);
            Label repairHint = MakeLabel("Checks the achievement files of every game at once", Theme.Small, Theme.Muted, Theme.Surface);
            FlatButton repairButton = new FlatButton { Text = "Open", Kind = ButtonKind.Secondary };
            repairButton.Click += (s, e) =>
            {
                using (RepairCenterWindow window = new RepairCenterWindow(this)) window.ShowDialog(this);
                HealthDigest.Request();
            };

            card.Controls.Add(title);
            card.Controls.Add(updateLabel);
            card.Controls.Add(updateHint);
            card.Controls.Add(updateToggle);
            card.Controls.Add(diagnosticsButton);
            card.Controls.Add(updateButton);
            card.Controls.Add(repairLabel);
            card.Controls.Add(repairHint);
            card.Controls.Add(repairButton);
            card.Resize += (s, e) =>
            {
                title.Location = new Point(20, 16);
                updateLabel.Location = new Point(20, 44);
                updateHint.Location = new Point(20, 64);
                updateToggle.Location = new Point(card.Width - 20 - updateToggle.Width, 46);
                diagnosticsButton.SetBounds(20, 100, Math.Min(190, card.Width - 40), 34);
                updateButton.SetBounds(20 + Math.Min(190, card.Width - 40) + 10, 100, 120, 34);
                repairLabel.Location = new Point(20, 156);
                repairHint.Location = new Point(20, 176);
                repairButton.SetBounds(card.Width - 20 - 100, 160, 100, 34);
            };
            return card;
        }

        // The tray menu can change this too, so re-read it whenever the window is shown.
        private void RefreshStartupToggle()
        {
            updatingStartupToggle = true;
            startupToggle.Checked = StartupManager.IsEnabled();
            updatingStartupToggle = false;
        }

        public void ShowActivityPage() => ShowPage(1);

        public void RefreshAfterSettingsRestore()
        {
            LoadSettings();
            settingsPage = ReplacePage(settingsPage, BuildSettingsPage);
            backupPage = ReplacePage(backupPage, BuildBackupPage);
            activityPage = ReplacePage(activityPage, BuildActivityPage);
            Program.ApplyOverlaySettings();
            RefreshActivity();
            RefreshBackupStatus();
            UpdateStatus();
        }

        private static Panel ReplacePage(Panel oldPage, Func<Panel> buildPage)
        {
            Control parent = oldPage.Parent!;
            int childIndex = parent.Controls.GetChildIndex(oldPage);
            bool wasVisible = oldPage.Visible;
            parent.Controls.Remove(oldPage);
            oldPage.Dispose();

            Panel newPage = buildPage();
            newPage.Visible = wasVisible;
            parent.Controls.Add(newPage);
            parent.Controls.SetChildIndex(newPage, childIndex);
            return newPage;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) return;
            try
            {
                RefreshStartupToggle();
                RefreshActivity();       // updates that arrived while the window was hidden
                RefreshBackupStatus();
            }
            catch { }
        }

        private CardPanel BuildObsStepsCard()
        {
            CardPanel card = NewCard();

            Label title = MakeLabel("Record the popup in OBS", Theme.Heading, Theme.Text, Theme.Surface);
            Label steps = new Label
            {
                Text = "1. Press Copy OBS URL in the Popups card.\n" +
                       "2. In OBS add a Browser source and paste the URL.\n" +
                       "3. Set its size to your canvas, e.g. 1920 x 1080.\n" +
                       "4. Drag it above your Game Capture.\n" +
                       "Add ?sound=1 to the URL if you record no desktop audio.\n" +
                       "Popups only show over a game in Borderless or Windowed mode.",
                Font = Theme.Small,
                ForeColor = Theme.TextDim,
                BackColor = Theme.Surface,
                TextAlign = ContentAlignment.TopLeft
            };

            card.Controls.Add(title);
            card.Controls.Add(steps);
            card.Resize += (s, e) =>
            {
                title.Location = new Point(20, 16);
                steps.SetBounds(20, 50, Math.Max(10, card.Width - 40), Math.Max(10, card.Height - 66));
            };
            return card;
        }

        private void SaveApiKey(FlatButton? button)
        {
            SavedApiKey = apiInput.Value.Trim();
            AppSettings.Current.SteamApiKey = SavedApiKey;
            AppSettings.Save();
            Program.TriggerDataDownload(games, SavedApiKey);
            LoadSettings(); // Reload in case of external changes
            if (button != null) FlashText(button, "Saved");
        }

        // ------------------------------------------------------------------ data

        private void LoadSettings()
        {
            SavedApiKey = AppSettings.Current.SteamApiKey;
        }

        private void LoadGames()
        {
            if (File.Exists(gamesFilePath))
            {
                try
                {
                    string json = File.ReadAllText(gamesFilePath);
                    if (!string.IsNullOrWhiteSpace(json)) games = JsonSerializer.Deserialize<List<TrackedGame>>(json) ?? new List<TrackedGame>();
                    bool normalized = false;
                    foreach (TrackedGame game in games)
                    {
                        game.NormalizeNotificationSettings();
                        string appId = game.AppId.Trim();
                        if (appId != game.AppId)
                        {
                            game.AppId = appId;
                            normalized = true;
                        }
                    }
                    if (normalized)
                    {
                        try { SaveGames(); } catch { }
                    }
                }
                catch { games = new List<TrackedGame>(); }
            }
        }

        private void SaveGames() => File.WriteAllText(gamesFilePath, JsonSerializer.Serialize(games, new JsonSerializerOptions { WriteIndented = true }));

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; this.Hide(); }
            base.OnFormClosing(e);
        }

        public List<TrackedGame> GetTrackedGames() => games;

        // Used by Restore: replaces the game list with the one from a backup.
        public void ApplyRestoredGameList(string json)
        {
            List<TrackedGame>? restored = JsonSerializer.Deserialize<List<TrackedGame>>(json);
            if (restored == null) return;

            foreach (TrackedGame game in restored)
            {
                game.NormalizeNotificationSettings();
                TrackedGame? existing = games.FirstOrDefault(g => g.AppId == game.AppId);
                if (existing != null) game.Cover = existing.Cover;   // keep covers that are already loaded
            }

            games = restored;
            SaveGames();
            RefreshGameListUI();
            Program.UpdateWatchers(games);
            foreach (TrackedGame game in games) LoadCoverInBackground(game);
            Program.TriggerDataDownload(games, SavedApiKey);
        }
    }
}
