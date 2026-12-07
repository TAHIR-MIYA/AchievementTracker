# Universal Achievement Tracker 🏆

A lightweight, standalone Windows desktop application that provides a universal, PS5-style achievement overlay for local, emulated, and Steam games. Built with C# and .NET 8, it utilizes asynchronous file monitoring and native Windows GDI32 rendering to deliver zero-latency UI popups without hooking into game memory.

---

## 🏗️ System Architecture

| Component | Technology | Description |
| :--- | :--- | :--- |
| **Core Engine** | `FileSystemWatcher` | Asynchronously monitors local state files (`.ini` / `.txt`) for state changes, bypassing file-lock collisions. |
| **Overlay UI** | Windows Forms + GDI32 | Renders a borderless, rounded-corner notification system that bypasses standard Windows focus stealing. |
| **Audio Subsystem** | `winmm.dll` API | Directly interfaces with the OS for native, zero-dependency `.mp3` playback. |
| **Steam Data** | Steam Web API | Loads achievement schemas, icons, and rarity data for games you add by Steam App ID. |

---

## 🚀 Installation Guide

The portable release is a single self-contained `.exe`; no installer or separate .NET download is required.

1. Download `AchievementTracker.exe` from the [latest GitHub release](../../releases/latest).
2. Save it somewhere you can keep it, such as `C:\Games\AchievementTracker\`.
3. Double-click `AchievementTracker.exe` to launch the app. It minimizes to the System Tray (bottom right of your taskbar).

The app stores your game list, settings, and cached achievement data in `%APPDATA%\AchievementTracker`, so it can run from a read-only folder and the single EXE can be replaced during updates. Data beside the EXE from older versions is migrated on first launch.

---

## ⚙️ Configuration & Steam Setup

Add games to the Library with their Steam App IDs. The app does not import your Steam library or require your Steam ID64.

Achievement names, descriptions, icons and rarity load from Steam without any setup. An optional Steam Web API key is only used as a fallback if Steam's keyless list is unavailable for a game. To add one:

1. Get a key from the [Steam Web API key page](https://steamcommunity.com/dev/apikey).
2. Open **Settings** from the app dashboard.
3. Paste the key into **Steam Web API key** and save.

The app also reads achievement data from supported local emulator files, including RLD! and EMPRESS formats.

---

## 🎮 How to Use & Test the Tracker

### Testing the PS5 Overlay (Local Watcher)
The application monitors your designated local achievements file for state changes. 
1. Open your local tracking file (e.g., `achievements.ini`) in Notepad.
2. Find an achievement marked as `Achieved=0`.
3. Change the value to `Achieved=1` and press **Ctrl+S** (Save).
4. The file-watcher engine will instantly detect the write operation, trigger the PS5-style UI overlay, and play the notification audio.
5. To test again, change it back to `0`, save, then change to `1` and save.

### Customizing the Audio and Icon
The application is designed to be modular. You can inject your own assets without recompiling the code:
* **Custom Sound:** Place an `.mp3` file named `unlock.mp3` beside the application to override the bundled sound.
* **Custom UI Icon:** Place an `.ico` file named `app_icon.ico` beside the application to override the tray/window icon.

*(Restart the application after changing assets to clear the memory cache.)*

---

## 🎥 Recording & Streaming (OBS)

OBS **Game Capture** only records what the game itself draws, so a separate popup window never shows up in it. Pick one of these:

| Method | How | Notes |
| :--- | :--- | :--- |
| **Browser Source (recommended)** | In the tracker dashboard click **Copy OBS URL**. In OBS: *Sources → + → Browser*, paste the URL, set Width/Height to your canvas (e.g. `1920 x 1080`). | Works together with Game Capture, no matter how the game renders. The popup is drawn by OBS itself. |
| **Display Capture** | Record the whole monitor instead of Game Capture. | Captures the desktop popup too. Don't enable the Browser Source as well, or you'll get two popups. |
| **Window Capture** | Add a *Window Capture* for the window titled `AchievementTracker Overlay`. | Least reliable, because the window only exists for ~5 seconds per unlock. |

**Browser Source options** (add to the end of the URL):

* `?pos=top-left`, `?pos=bottom-right`, `?pos=bottom-left` – move the popup (default is `top-right`).
* `?sound=1` – play the unlock sound inside the browser source. Tick *Control audio via OBS* on the source so it lands in your recording.

Open **Settings** in the app to use the **Test popup** button, switch the **Desktop popup** and **OBS browser overlay** on or off, and set the **Sound volume** of the desktop popup.

* `&volume=0.3` - volume of the sound inside the browser source (0 to 1, used together with `?sound=1`).
* `&pos=bottom-left` and `&seconds=8` - override the position and duration chosen in **Settings** (otherwise the app's settings are used, live).

---

## ✨ Features

* **Rarity:** the popup and the achievement list show how rare each achievement is (for example "Rare 4.2%"), from Steam's global unlock percentages. Rare and ultra rare ones are highlighted in gold. No API key needed.
* **Auto-fill and covers:** type a Steam App ID and the game's real name is filled in from the Steam store. A wrong App ID is flagged right away. Games show their Steam cover art in the Library (cached in `%APPDATA%\AchievementTracker\covers`).
* **Library search:** quickly filter tracked games by name or Steam App ID; the library shows how many games match.
* **In-game achievement list:** press **Ctrl+Shift+K** to open or close a topmost achievement list. The tracker matches the foreground game when its install folder is known, or uses the game selected in the Library. Search, filters, rarity and unlock dates are available in the overlay. You can also toggle it from the system tray.
* **Progress milestones:** when a CODEX-style achievement file records `CurProgress` and `MaxProgress`, popups can announce each new 25%, 50%, or 75% milestone. This is enabled by default and can be switched off in **Settings → Popups**. Existing progress is baselined at startup, so it does not trigger a retroactive popup.
* **Popup styles:** choose Classic, Steam, PlayStation, Xbox or Minimal directly in **Settings → Popups**. Use **Test popup** to preview the global choice. Each game can use a different style or inherit the global choice.
* **Windows notifications:** optionally show a native Windows taskbar notification for each achievement. Turn off **Desktop popup** to use the Windows notification by itself; the OBS overlay remains independently controlled.
* **Per-game popup settings:** open a game's **Notification settings** to override popup style, position, duration and sound volume, or turn progress milestones on or off for that game. **Global** inherits the corresponding app setting. Position, style and duration apply to desktop and OBS popups; OBS sound volume overrides apply when `?sound=1` is enabled.
* **Game Health:** select a tracked game and choose **Check game health** to scan its supported local achievement files for read/format issues. Scanning is read-only. For an unreadable per-game file, **Repair selected issue** finds the newest valid matching backup, asks before replacing the file, and creates a safety copy first. GSE files shared across games can be restored from **Backup → Restore** to avoid reverting other games.
* **Popup settings:** choose the corner (top left, top right, bottom left, bottom right) and how long the popup stays (3, 5, 8 or 12 seconds). The OBS overlay follows the same settings.
* **Activity:** every unlock is recorded (newest 500 are kept) and listed on the **Activity** tab with the game, time and rarity. Turn on **Screenshot on unlock** to also save a picture of your game to `Pictures\AchievementTracker\<game>\`; double-click an entry to open its screenshot. Screenshots work in Borderless or Windowed mode, in true fullscreen they can come out black.
* **Search and filters:** in a game's achievement list, search by name or description and switch between All, Unlocked and Locked.
* **Timeline:** each unlocked achievement shows the date you got it, a bar chart in the header shows when you unlocked things (per day, week or month) and how many days it took, and the **Recent** filter lists your unlocks newest first. The dates come from the emulator's own files (`UnlockTime` in CODEX-style files, `earned_time` for Goldberg).
* **More local achievement sources:** reads RLD! INI files and EMPRESS `achievements.json` files in supported locations, as well as the existing CODEX-style and Goldberg formats.
* **Progress in the Library:** every game card shows how many achievements you have (for example "12 of 24 unlocked"), a percentage and a progress bar that turns green when you finish the game. The totals come from Steam's public achievement list, so no API key is needed. Ultra rare unlocks (under 5% of players) get a gold border on the popup, on screen and in OBS.
* **Milestone popups:** when an unlock takes a game past 25, 50, 75 or 100 percent of its achievements, a special popup shows the game's cover art and how far you are (for example "Elden Ring: 50% complete, 12 of 24"). It needs the game's achievement names, which the app loads from Steam by itself. Switch it off under **Settings, General**, or try it with **Test milestone popup** in the tray menu.
* **Start with Windows:** turn it on in **Settings, General** (or from the tray menu) and the tracker starts hidden in the tray when you log in, so no unlock is missed. The tray menu also has **Open Activity** and **Test popup**. It uses your own Run list in the registry, so no administrator rights are needed. If you move the app, start it once from its new place and it fixes its own entry.
* **Updates:** the app can quietly check GitHub for a newer release once a day. Turn automatic checks off, or choose **Check now**, in **Settings → General**. Updates open the release page; the app never downloads or installs them automatically.
* **Stats and export:** the **Activity** tab shows unlocks this week, your rarest unlock, your most active game and your daily streak, and **Export CSV** saves the whole history as a file Excel opens correctly.
* **Diagnostics export:** choose **Settings → General → Export diagnostics** to create a ZIP with app/system status and the tracker's event log. The export excludes the Steam API key, tracked game names and App IDs, save files, screenshots, and configured folder paths.
* **Backup (including game saves):** on the **Backup** tab, pick a folder (inside Google Drive, OneDrive or Dropbox if you want it in the cloud) and the app saves a zip with the **save files of your tracked games**, their achievement files, your unlock history and game list. It runs when you press **Back up now**, 30 seconds after an unlock (at most every 10 minutes), and once a day at startup. Save locations come from the community Ludusavi database (downloaded once, about 18 MB); in the Library, **Find saves** shows what was found for a game and **Add folder** adds one by hand. The 10 newest zips are kept, your Steam API key is never included, and a `README.txt` inside each zip explains how to restore by hand.
* **Restore:** **Restore from backup** (on the Backup tab) lists your backups, shows exactly what each one contains and where it will be written, and restores only what you tick. Files that would be replaced are first copied into a safety zip in `%APPDATA%\AchievementTracker\restore_safety`, restores can only write to save, achievement and app-data locations, and restored achievements do not trigger popups. Backups made before this version have no restore map and must be restored by hand.

> Note: popups can't appear over a game in *exclusive fullscreen*. Use *Borderless/Windowed* mode in the game's video settings.
> The interactive achievement list also works best in *Borderless/Windowed* mode; some exclusive-fullscreen games draw over other windows.

---

## 📦 Installer

To give the app to friends as a single setup file, run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\installer\build-installer.ps1` (needs the free Inno Setup, see `installer\INSTALLER.md`). The result, `installer\Output\AchievementTracker-Setup-1.0.0.exe`, installs for the current user without an administrator prompt, includes the .NET runtime, adds Start menu and optional desktop shortcuts, can start with Windows, and updates cleanly over an older version. Only one copy of the app runs at a time: starting it again just shows the window of the copy that is already in the tray.

---

## 💻 Developer Guide: Building from Source

If you wish to fork this repository and compile the binary yourself, follow these steps:

**Prerequisites:**
* [Visual Studio Code](https://code.visualstudio.com/)
* [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)

**Build Instructions:**
1. Clone the repository: `git clone https://github.com/TAHIR-MIYA/AchievementTracker.git`
2. Open the directory in VS Code.
3. Open a new Terminal (`Ctrl + ~`).
4. Run the publish script to create one self-contained Windows x64 EXE:
   ```bash
   .\publish-single-file.ps1 -Version 1.7.0
   ```
5. The script verifies that `Release\single-file\` contains only `AchievementTracker.exe`. Upload that EXE as an asset on a GitHub Release; the website's download button already points to the latest release.
