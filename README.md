# ExtraDim

A small Windows tray app that dims your screens below the lowest brightness your monitor allows.

## Features

- **Extra dimming** up to 90% with a black, click-through overlay on every monitor (never fully black, so the screen always stays usable).
- **Smart dimming**: measures how bright each screen is and gives dark content less dimming (at least 70% of the slider), fading smoothly over a few seconds so it doesn't jump around.
- **Warm tint**, **contrast** and **gamma** sliders.
- Screenshots and screen recordings stay at normal brightness.
- Dark-mode window, tray icon, optional start with Windows.

## Shortcuts

| Keys | Action |
| --- | --- |
| Ctrl+Alt+Down | Darker |
| Ctrl+Alt+Up | Brighter |
| Ctrl+Alt+End | Reset everything |

Double-click a slider to reset just that one. Closing the window keeps ExtraDim running in the tray; use the tray menu's **Exit** to quit.

## Download

Download `ExtraDim.exe` from this repository and run it. It needs Windows 10 or 11 with .NET Framework 4 (built in).

## Build it yourself

No SDK needed; it uses the C# compiler that ships with Windows:

```powershell
.\build.ps1
```
