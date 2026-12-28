# macish-windows

Small tweaks that make Windows 11 feel more like a Mac.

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

## Works well with

[PeekDesktop](https://github.com/shanselman/PeekDesktop): click the wallpaper to show the desktop.
