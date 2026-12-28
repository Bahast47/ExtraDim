# ExtraDim

A small Windows tray app that dims your screens below the lowest brightness your monitor allows.

## Features

- **Extra dimming** with a black, click-through overlay on every monitor. 100% on the slider is 95% black, never fully black, so the screen always stays usable.
- **Per-screen settings**: every monitor gets its own sliders, shown under its model name, and its own On/Off button. Tick "Same settings as the other ticked screens" on the monitors that should share one set of values.
- **Smart dimming**: measures how bright each screen is and gives dark content less dimming (at least 70% of the slider), fading smoothly over a few seconds so it doesn't jump around.
- **Warm tint**, **contrast** and **gamma** sliders. The warm tint has its full range when all screens are on and share their settings; otherwise Windows limits it to about 65%.
- Screenshots and screen recordings stay at normal brightness.
- Dark-mode window, tray icon, optional start with Windows.

## Shortcuts

| Keys | Action |
| --- | --- |
| Ctrl+Alt+Down | Darker |
| Ctrl+Alt+Up | Brighter |
| Ctrl+Alt+End | Reset everything |

Darker and Brighter act on the screen the mouse is on, and on the screens sharing its settings.

Double-click a slider to reset just that one. Closing the window keeps ExtraDim running in the tray; use the tray menu's **Exit** to quit.

## Download

Download `ExtraDim.exe` from this repository and run it. It needs Windows 10 or 11 with .NET Framework 4 (built in).

## Build it yourself

No SDK needed; it uses the C# compiler that ships with Windows:

```powershell
.\build.ps1
```
