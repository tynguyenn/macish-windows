<img src="src/MacishWindows/icon.png" width="96" alt="">

# Macish Windows

A small app that makes Windows 11 feel more like a Mac. It's written in C# (WPF), and it's an early version.

## What it does

### Sidebar, like Stage Manager

- Shows live previews of the windows you aren't using, on each monitor. Click one to bring it into view, and the windows you were using go to the sidebar.
- Previews lean toward the middle of the screen. Tilting needs Windows 11.
- Full-screen games open from their card without being knocked out of full screen. Windows has no live preview of them, so their card shows a picture from when you left the game.
- Close the window you're using, and the one it replaced comes back.
- Hides when a window covers it. Touch the screen edge to bring it back, or keep it always visible.

| To do this | Do this |
|---|---|
| Add a window to the ones you're using | Right-click its card, or drag the card into the screen |
| Make a group | Drag a card onto another |
| Split a group | Right-click its card |
| Put a window away | Drag it to the sidebar and let go when it shrinks |

### Show the desktop

Click the wallpaper to put away your windows and the sidebar. Click it again to bring them back. A setting makes it clear every monitor.

### Window placement

Drag a window to another monitor and it goes to the spot you saved for that app. Drag it back and it gets the size it had before. Hold `Ctrl` while dropping it to skip that.

To save a spot, open Settings > Placement and click **Add app**. Pick an open app and a monitor, put its window where you want it, and click **Save**. Each app can have one spot per monitor. Apps without a spot are left alone.

### Screenshots

- `Alt+Shift+4` opens the Windows Snipping Tool.
- The new screenshot appears in the bottom right corner for a few seconds. Drag it into an app and it's removed from your Screenshots folder (it goes to the Recycle Bin). Leave it alone and it stays saved. Click it to open it.

### Sound control

A small piece of glass on the desktop. Click to switch between your speakers and headphones, and drag the slider, or scroll, to change the volume. It lies below your windows, so click the wallpaper if something covers it. Drag it by an empty part to move it.

To hide it, open Settings > Sound > Home, click **Choose**, and draw a box around a spot on your wallpaper, such as a logo. Click that spot to open the control, and anywhere else to close it.

Settings > Sound has a clear or frosted look, and which outputs to switch between. The glass needs Windows 11.

If your speakers and headphones share one sound card and show up as a single output, look in its own app for an option to split the front and back ports. In Realtek Audio Console, it's under Device advanced settings.

### Apps on your wallpaper

Open a folder of apps or games from a spot on your wallpaper, such as a logo. Click the spot and a glass panel opens above it. Click an app to start it, or anywhere else to close the panel.

1. Open Settings > Apps and click **Add group**.
2. Pick a folder on your desktop, or any other folder.
3. Draw a box around a spot on your wallpaper.

Shortcuts that are loose on your desktop can show up in a group too. Pick one for each in the same place. They aren't moved.

To clear your desktop, turn on **Hide desktop icons**. It's the same as right-clicking the desktop and turning off View > Show desktop icons, so it stays that way if you quit the app.
## Setup

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download).
2. Download or clone this repo.
3. Run this in the repo's folder:

   ```powershell
   dotnet run -c Release --project src/MacishWindows
   ```

4. Turn off the Snipping Tool's own notification, or it covers the screenshot in the corner: Windows Settings > System > Notifications > Snipping Tool > Off.
5. To open the app when you sign in, turn on Settings > General > Start with Windows.

If you use other tools that do the same things, such as one that shows the desktop when you click the wallpaper, quit them first. Otherwise both will react.

## Settings

Click the tray icon to open them.

| Page | What's there |
|---|---|
| Sidebar | Turn it on or off, always visible, and each monitor's side and card size |
| Look | Background, app icon size, tilt, edge padding, app names |
| Groups | Show one group at a time, and how groups work |
| Dragging | How close to the sidebar a window shrinks, and where the cursor holds it |
| Placement | Saved spots for your apps |
| Animation | Speeds |
| Sound | The sound control's look and position, and its outputs |
| Apps | Groups of apps on your wallpaper, and hiding desktop icons |
| General | Start with Windows, wallpaper clicks, screenshots |

## The older script

`monitors.ahk` is an [AutoHotkey v2](https://www.autohotkey.com/) script that placed windows and added `Alt+Shift+4` before the app could. You don't need it anymore. If it's still running, exit it from its tray icon, and remove its shortcut from the `shell:startup` folder if you added one.
