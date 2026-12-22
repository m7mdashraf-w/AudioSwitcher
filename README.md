# AudioSwitcher

A Windows output switcher with one thing the others do not have: **an overlay you can actually touch that never takes focus.**

Press one hotkey to move between your headset and your speakers, and a second one to move between your microphones. Each device remembers its own volume. The small panel that confirms the change stays on top of a fullscreen game, lets you click the device name to switch back, and lets you drag the volume bar with the mouse, all without the game ever losing focus.

![The overlay](screenshots/overlay.png)

Everything is set in one window, opened by left-clicking the tray icon:

![The settings window](screenshots/settings.png)

## What it does

- **Two global hotkeys**: one cycles the default output device, one cycles the default input device (microphone). Either can be turned off.
- **Microphone volume too.** Where the driver exposes it, dragging the bar sets the microphone level, with the same per-device memory.
- **Per-device volume memory.** Every output device keeps its own level. Switch away and back, and it comes back exactly where you left it, not at one shared level.
- **An interactive overlay.** It appears above the taskbar, centred, and fades out on its own:
  - pointer over it holds it open, moving away starts the fade
  - **click the device name** to switch to the other device, the panel updates in place
  - **drag the volume bar** (or click a point on it) to set that device's level, and the level is remembered
- **Never takes focus.** The overlay is a `WS_EX_NOACTIVATE` + `WS_EX_TOOLWINDOW` window. Clicking it does not activate it, so the foreground window never changes. That is what makes it safe to use inside a game.
- **No console, no taskbar button, one instance.** It is a plain WinForms app, not a script host.
- **Mouse wheel over the panel** moves the volume in small steps, 2% a notch, on the output and the input panel alike. The panel does not move and the number follows the wheel the same way it follows the drag. The notch is used by the panel, so the app underneath does not scroll.
- **A tray icon and a real settings window.** Left-click the tray icon to open Settings: both hotkeys, the output and input devices, the overlay and how long it stays, and Start with Windows. It is laid out in sections with a switch for every setting, follows the Windows light or dark theme including the title bar, and Save applies everything immediately: no file to edit and no restart.
- **Devices are a list, not a filter.** Every output and input device the app finds is listed with a switch; click anywhere on a row to take that device in or out of the cycle. No names to type and no syntax to learn. The list refreshes when devices come and go, and it keeps the switches you already set.
- **Start with Windows is a real logon task.** Switching it on registers the scheduled task, switching it off removes the task, and the window reads the task's actual state when it opens, so a task deleted by hand shows as off. This is the same task `install.ps1` creates.
- **Names that tell two devices apart.** When two devices would look the same on screen ("Speaker" and "speakers"), the panel shows the hardware instead: "Realtek Audio", "DualSense Wireless Controller".
- **The picture follows the device.** A speaker for speakers, a headphone for headphones and headsets, a microphone for microphones, on both panels.

## Requirements

- Windows 10 or 11, 64-bit or 32-bit.
- .NET Framework 4.x, which is part of Windows. Nothing to install, no runtime to download.
- Nothing else. No AutoHotkey, no NirSoft tools, no third-party binaries.

## Build

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

This calls the C# compiler that ships with Windows (`csc.exe`) and produces `AudioSwitcher.exe`. There is no SDK, no NuGet and no internet in the build path.

## Install

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

It registers a scheduled task called `AudioSwitcher` that runs at logon, starts the app now, and adds a Start Menu shortcut you can double-click to start it by hand. To remove everything:

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

## Hotkey and config

Everything lives in `AudioSwitcher.ini`, next to the exe. It is created with defaults on first run.

You never have to open that file. Left-click the tray icon for a settings window that covers every option below and applies it the moment you save. Devices are chosen there with a switch each, and the window writes the include and exclude lists below for you. The ini stays the on-disk store, and the window has two buttons for anyone who wants it: **Open the ini file** and **Reload from file**. A hand edit to the ini is picked up within a second, without a restart.

| Option | Default | Meaning |
| --- | --- | --- |
| `Hotkey` | `Ctrl+Alt+F10` | Output device. Ctrl, Alt, Shift and Win can be combined with a letter, a digit or F1-F24. Change it in the settings window and it takes effect at once. |
| `HotkeyInput` | `Ctrl+Alt+F9` | Input device. Empty turns input switching off. |
| `Devices` | empty | Optional include filter. Empty means every active output device, which is what you want on a new machine. |
| `Exclude` | empty | Optional. Devices to leave out of the cycle, for example a controller that Windows lists as a speaker. |
| `DevicesInput` | empty | Optional include filter for input devices. |
| `ExcludeInput` | empty | Optional exclude filter for input devices. |
| `HoldMs` | `1400` | How long the overlay stays up before fading, in milliseconds. |
| `ShowOverlay` | `1` | Set to `0` for a silent switcher with no overlay at all. |

**Nothing needs configuring.** The device list is read from Windows every time you press the hotkey, so a new machine works with no config at all, and a device you plug in is picked up on the next press without restarting.

The cycle order is **by device name, alphabetically** (`Headphone`, `Speaker`, `Speakers`...). That order is stable across reboots, which the raw Windows enumeration order is not.

Filter names can be written either short (`Headphone`) or as the full name Windows reports (`Headphone (Realtek(R) Audio)`). Both match. In the settings window you never type them: switching a device off adds its full name to `Exclude` for you. A typical filter is a controller that shows up as an output device: `Exclude=Speakers`.

When two devices share a short name (two devices both called "Headset Microphone", for example), use the full name to target just one of them: `ExcludeInput=Headset Microphone (2- DualSense Wireless Controller)`.

Volume memory is kept in `state.ini`, one `level<TAB>endpoint id<TAB>device name` line per device. It is keyed on the endpoint id rather than the name, so renaming a device does not lose its level, and the name is kept beside it only so the file is readable. You can edit the level by hand.

## How it works

- **Default device** is read and set through Core Audio: `IMMDeviceEnumerator` for enumeration, `IMMDevice.Activate` for `IAudioEndpointVolume` (volume), and `IPolicyConfig` for changing the default endpoint.
- **Hotkey** is `RegisterHotKey` on a hidden window, registered with `MOD_NOREPEAT` so holding the key cannot queue a pile of switches. One press that arrives mid-switch is allowed through, so a quick double press toggles back; a spammed key cannot build a backlog.
- **Overlay** is a `Form` overriding `CreateParams` to add `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`, shown with `SW_SHOWNOACTIVATE`, drawn by hand with GDI+, animated by a timer, and hidden (not just transparent) when it is done, so it can never sit invisibly over the screen eating clicks.
- **Mouse wheel** is read through a `WH_MOUSE_LL` low-level hook, installed only while the overlay is visible. The hook sees the notch before the focused window does; when the pointer is over the panel it is used for the volume and swallowed, so the app underneath does not scroll. The level is written to `state.ini` once the turning stops, the same way a drag saves on mouse up.
- **Settings window** is drawn by hand on top of plain WinForms: rounded cards, a palette read from the Windows app theme (`AppsUseLightTheme`), and a `DwmSetWindowAttribute` call for the dark title bar. Device rows are rebuilt from the same enumeration the hotkey uses, and a timer compares the device set every 1.5 seconds so the list follows devices coming and going without losing the switches you set.
- **State** is a plain text file, saved after every switch and every volume change.
- **Devices are enumerated on every press**, never cached, and the cycle is sorted by name. If the device you are leaving has disappeared, the next press falls back to the first device in the cycle instead of failing, and a device that comes back is picked up with its remembered level.

## When something looks wrong

```powershell
.\AudioSwitcher.exe --diagnose
```

writes `AudioSwitcher.diagnose.txt` next to the exe: every output and input endpoint, its current level, whether Windows lets this program change that level, and what is remembered for it. If a device misbehaves, that file says why.

Microphone levels are the one thing that depends on the driver. Windows only exposes a settable level for a microphone when the driver provides one; where it does not, the panel says "volume not adjustable by Windows" and the bar is left out, while switching still works.

## Limitations

- **Fullscreen exclusive games.** No normal window can draw over a game that is running true exclusive fullscreen. The overlay works over borderless and windowed fullscreen, which is what most games including Rocket League use by default. If a game covers the overlay, set it to borderless windowed.
- `IPolicyConfig` is undocumented, though stable since Windows 7 and used by essentially every audio switcher on Windows. If a future Windows release changes it, changing the default device would break while the rest keeps working.
- Volume memory is keyed on the endpoint id, so renaming a device keeps its level. Reinstalling a driver that creates a new endpoint does not.
- One hotkey per side. There is no per-device hotkey; a device is reached by cycling, with the ones you switch off in Settings left out.
- Microphone volume is only adjustable where the driver exposes an endpoint volume. Most do; some USB interfaces and virtual cables do not.
- The overlay is drawn on the primary screen.

## License

MIT. See [LICENSE](LICENSE).



