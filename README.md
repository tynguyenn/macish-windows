<img src="src/MacishWindows/icon.png" width="96" alt="">

# macish-windows

Small tweaks that make Windows 11 feel more like a Mac.

## The sidebar app

A Stage Manager style sidebar for each monitor, written in C# (WPF). It's an early version.

- Shows live previews of the windows you aren't using. Click one to bring it into view, and the windows you were using go to the sidebar.
- Previews lean toward the middle of the screen, like on a Mac. You can change how much, or make them flat. Tilting needs Windows 11.
- Windows fly between the sidebar and the screen when you click a card. The speed is a setting.
- Hides when a window covers it. Touch the screen edge to bring it back.
- Groups windows on one card. Drag a card onto another to group them, or out into the screen to add it to the windows in use. Right-click a single window to do the same, or a group to split it. Drag an open window toward the sidebar to put it away. It shrinks once it's close enough to let go.
- Click the wallpaper to put away that monitor's windows and sidebar. Click it again to bring them back. A setting makes it clear every monitor. If you use PeekDesktop, quit it first, or both will react.
- Shows new screenshots in the bottom right corner for a few seconds. Drag one into an app and it's removed from your Screenshots folder (it goes to the Recycle Bin). Leave it alone and it stays saved.
- Each monitor has its own side (left, right or bottom) and card size.
- Settings for app icon size, app names, tilt, spacing, dragging distances, background, slide speed, starting with Windows and more. Click the tray icon to open them.

To build and run it, install the [.NET 10 SDK](https://dotnet.microsoft.com/download), then:

```powershell
dotnet run -c Release --project src/MacishWindows
```

## What `monitors.ahk` does

- **Places windows for you.** Drag an app from the main monitor to another one and it moves to a preset spot and size.
  - Spotify: bottom third
  - Chrome: top two thirds
  - Apps without a rule are left alone.
- **Keeps the size when you want it.** Hold `Ctrl` while dropping a window to skip the resize.
- **Mac-style screenshots.** `Alt+Shift+4` opens the Windows snipping box.

## Setup

1. Install [AutoHotkey v2](https://www.autohotkey.com/).
2. Download or clone this repo.
3. Double-click `monitors.ahk`.

To run it at startup, press `Win+R`, enter `shell:startup`, and put a shortcut to `monitors.ahk` in that folder.

The script treats the display marked as main in Windows Settings as the main monitor, and never resizes windows dropped there.

## Add an app

Add a line next to the other rules in `monitors.ahk`, then double-click the script to reload it:

```autohotkey
rules["Discord.exe"] := [0, 0.5, 1, 0.5]   ; bottom half
```

The numbers are left, top, width and height, as fractions of the screen. App names are listed in Task Manager's Details tab.
