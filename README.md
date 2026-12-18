# NothingBuds for Windows, a small fork

Fork of [romangobb/nothing-buds-windows](https://github.com/romangobb/nothing-buds-windows).

I changed the app because the original version didn't work with my earbuds (CMF Buds Pro 2). While I was at it, I reworked the design and added a few small features.

Thanks to the original repo ❤️: all the work on the Nothing protocol comes from there. The original README is in [README.upstream.md](README.upstream.md).

<p align="center">
  <img src="docs/window-en.png" width="360" alt="Main window">
  &nbsp;
  <img src="docs/panel-en.png" width="330" alt="Quick panel">
  &nbsp;
  <img src="docs/auto-en.png" width="360" alt="Auto tab">
</p>

## What's different

**Making it work**
- The app finds the right Bluetooth channel by itself (through SDP). The channel was hard-coded, and it was the wrong one on my earbuds.
- The connection is reliable: time limits, no more ghost connections that locked the earbuds, no more duplicate connections.
- When a connection fails, the app waits longer and longer before trying again, so it doesn't keep the earbuds busy (that could make the music drop, on the phone too).
- The scan only tries devices that look like Nothing or CMF earbuds, instead of every paired device.
- Only one copy of the app runs at a time.

**Sharing with your phone**
- The earbuds accept only one control connection at a time. The app gives it back to the phone 30 s after you close the window, and takes it again when you reopen it.
- A "Hand over to phone now" button gives it back right away.

**Design**
- Theme inspired by Nothing OS: black, graphite cards, dot-matrix numbers.
- Tray icon with the battery % drawn in dots.
- Quick panel when you click the tray icon: battery, time left, noise control, volume and the track playing.
- Window with 5 tabs (Home, Sound, Find, Auto, Settings), Ctrl+1 to 5 to switch between them.
- In English, or in French when Windows is in French.

**Small features**
- Battery read through Windows, even while the phone has the earbuds.
- Noise control modes from the tray icon menu.
- Dot pop-up when the earbuds connect (with left / right / case battery), and a red one when the battery is low. Windows notification when charging is complete.
- The app tells you when a new version is out on GitHub (Download button in Settings).
- Estimated time left.
- Rename your earbuds by clicking their name in Settings › Devices (the name shows everywhere in the app).
- Earbuds volume as dots in the quick panel (click, drag or scroll).
- Click the music progress bar to jump forward or back (when the app playing allows it).
- During calls (any app using the microphone): Vocals EQ and Transparency, then back to your previous settings.
- Low lag turned on automatically during fullscreen games.
- Device info, other devices connected to the earbuds.

**Taken from [Deepanshu0211's fork](https://github.com/Deepanshu0211/nothing-buds-windows)** (thanks too 🙏)
- Windows switches its sound to the earbuds as soon as they connect.
- Per-app profiles: noise control, EQ and latency change when an app comes to the front, then go back.
- Track playing (Spotify, browser…) in the Home card: cover, dot progress, previous / play / next.
- Radar to find a lost earbud from its Bluetooth signal: 10 dots, steady readings, and "warmer" or "colder" as you walk.
- Small dot pop-up when the mode changes outside the window (tap on the earbuds, profile, call, game).
- Dual connection: see the PC and the phone connected to the earbuds, disconnect one, turn multipoint on or off.
- Nothing/CMF earbuds connected to Windows are added by themselves, no need for "Add device".

Every automation has its own switch in the settings.

## Install

Windows 10 (2004) or newer, with the [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0).

**Easiest**: download the zip from the [latest release](https://github.com/icare0/nothing-buds-windows/releases/latest), unzip it, then run this in that folder:

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1 -Autostart
```

**From source** (needs the .NET SDK):

```powershell
git clone https://github.com/icare0/nothing-buds-windows
cd nothing-buds-windows
dotnet publish NothingBuds.csproj -c Release --no-self-contained -o publish
powershell -ExecutionPolicy Bypass -File install.ps1 -Autostart
```

The earbuds must already be paired with Windows. If the app can't find them, close Nothing X on your phone: it keeps the control connection.

Tip: `NothingBuds.exe --panel` opens the quick panel directly, for example from a PowerToys keyboard shortcut.

## License

MIT, like the original project. Unofficial project, not affiliated with Nothing Technology Limited.
