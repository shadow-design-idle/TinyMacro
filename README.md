# TinyMacro

A lightweight, transparent mouse-and-keyboard recorder/player for Windows — a TinyTask-style automation tool.

Built with C# and WPF on .NET Framework 4.8. No installer, no NuGet packages, and no network access required.

## Preview

![TinyMacro Application](assets/tinymacro-preview.png)

## Features

- **Record & Replay:** Record mouse movements, clicks, and keyboard input.
- **Persistent Recordings:** Recordings are automatically saved so you don't have to record them again every time you open the application.
- **Loop Playback:** Repeat recordings indefinitely or for a specified number of times.
- **Playback Speed:** Choose between 0.5x, 1x, 2x, and 5x playback speeds.
- **Pause & Resume:** Pause and continue playback whenever needed.
- **System Tray:** Minimize the application to the Windows notification area.
- **Import & Export:** Import and export recordings.
- **Global Hotkeys:** Control recording and playback even while the application is minimized.
- **Emergency Stop:** Immediately stops recording and playback and releases held inputs.
- **Lightweight:** Small executable with no external package dependencies.

## Build and Run

Run the following commands in PowerShell from the project directory.

**Build:**

```powershell
.\build.ps1
```

Builds `bin\TinyMacro.exe`.

**Build and launch:**

```powershell
.\build.ps1 -Run
```

**Build and run tests:**

```powershell
.\build.ps1 -Test
```

The build uses the C# compiler located in:

`C:\Windows\Microsoft.NET\Framework64\v4.0.30319`

It targets C# 5, so no separate .NET SDK is required.

## Default Hotkeys

Global hotkeys work even while TinyMacro is minimized. They can be rebound in Settings.

| Action | Key |
|---|---|
| Start / Stop Recording (stopping saves) | F8 |
| Start / Stop Playback | F9 |
| Pause / Resume | F10 |
| **Emergency Stop** | Pause / Break |

Windows reserves F12 for debuggers, so it cannot be used as a hotkey.

## Project Structure

```text
TinyMacro/
├── assets/
│   ├── app.ico
│   ├── app.manifest
│   └── tinymacro-preview.png
│
├── src/
│   ├── HotkeyManager.cs
│   ├── InputRecorder.cs
│   ├── InputSink.cs
│   ├── MacroPlayer.cs
│   ├── MainController.cs
│   ├── MainWindow.xaml
│   ├── Native.cs
│   ├── Program.cs
│   ├── Recording.cs
│   └── Storage.cs
│
├── tests/
│   └── CoreTests.cs
│
├── build.ps1
├── README.md
└── .gitignore
```

## Data Storage

TinyMacro stores its data in:

`%APPDATA%\TinyMacro`

This includes:

- `Recordings\*.tmr` — Saved recordings.
- `settings.ini` — Application settings.
- `error.log` — Error log.

## Recording Format

Recordings use the `.tmr` plain-text format.

Example:

```text
TINYMACRO 1
created: 2026-12-20T14:03:11
events: 4
duration: 260
---
0 move 100 200
15 down left 100 200
80 up left 100 200
200 kdown 65 30 0
```

Keyboard events store the virtual key, scan code, and extended-key flag.

## Behaviour and Limitations

- Input aimed at TinyMacro's own window, its own hotkeys, and input injected by other programs (including its own playback) is never recorded.
- Coordinates are absolute screen pixels (per-monitor DPI aware). Keep target windows where they were when recording.
- Windows blocks input into windows running as administrator (UIPI). Run TinyMacro as administrator if you need to automate one.
- Playback uses absolute cursor positions. Games that lock the cursor and read relative mouse movement (for example, first-person camera control) will not respond to it.
- The emergency stop works while minimized or hidden in the system tray and releases every key and mouse button playback was holding.
- No stealth, process hiding, anti-cheat bypass, or CAPTCHA bypass. Check a game's rules before automating it.

## Technologies

- C#
- WPF
- .NET Framework 4.8
- Win32 API
- Windows Input Hooks
- PowerShell

## Author

Created as an independent software project.

