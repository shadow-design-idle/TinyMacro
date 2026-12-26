# TinyMacro

A small, transparent mouse-and-keyboard recorder/player for Windows (a TinyTask-style tool).
C# + WPF on the .NET Framework 4.8 that ships with Windows 11. No installer, no NuGet packages, no network access.

## Build and run

```powershell
.\build.ps1          # builds bin\TinyMacro.exe (about 90 KB, copy it anywhere)
.\build.ps1 -Run     # build and launch
.\build.ps1 -Test    # build and run the core test suite (moves the real mouse for a few seconds)
```

The build uses the C# compiler in `C:\Windows\Microsoft.NET\Framework64\v4.0.30319` (C# 5), so no SDK is needed.

## Default hotkeys (global, work while minimized; rebind in Settings)

| Action | Key |
|---|---|
| Start / stop recording (stop saves) | F8 |
| Start / stop playback | F9 |
| Pause / resume | F10 |
| **Emergency stop** (halts playback and recording at once) | Pause/Break |

Windows reserves F12 for debuggers, so it cannot be used as a hotkey.

## Layout

```
src/Core/Native.cs          Win32 P/Invoke
src/Core/Recording.cs       event model + .tmr text format
src/Core/InputRecorder.cs   low-level hooks on a private thread (exists only while recording)
src/Core/MacroPlayer.cs     playback thread: timing, loop, speed, pause, stop, held-input release
src/Core/InputSink.cs       SendInput output (behind an interface so the player is testable)
src/Core/HotkeyManager.cs   global hotkeys on a private thread, independent of the UI
src/Core/Storage.cs         recordings folder, settings, error log
src/UI/MainWindow.xaml      dark UI (embedded resource)
src/UI/MainController.cs    glue between UI and core
tests/CoreTests.cs          automated tests using real input APIs
```

Data lives in `%APPDATA%\TinyMacro` (`Recordings\*.tmr`, `settings.ini`, `error.log`).

## Recording format (`.tmr`, plain text)

```
TINYMACRO 1
created: 2026-12-20T14:03:11
events: 4
duration: 260
---
0 move 100 200
15 down left 100 200
80 up left 100 200
200 kdown 65 30 0        (virtual-key, scan code, extended flag)
```

## Behaviour and limits

- Input aimed at TinyMacro's own window, its own hotkeys, and input injected by other programs (including its own playback) is never recorded.
- Coordinates are absolute screen pixels (per-monitor DPI aware). Keep target windows where they were when recording.
- Windows blocks input into windows running as administrator (UIPI). Run TinyMacro as administrator if you need to automate one.
- Playback uses absolute cursor positions. Games that lock the cursor and read relative mouse movement (for example, first-person camera control) will not respond to it.
- The emergency stop works while minimized or hidden in the tray, and releases every key and mouse button playback was holding.
- No stealth, no process hiding, no anti-cheat or CAPTCHA bypass. Check a game's rules before automating it.
