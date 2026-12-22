# Changelog

## v0.2.0 - 2026-12-22

- Input (microphone) switching on its own hotkey, with the same overlay,
  per-device memory and drag-to-set volume as the output side.
- The volume number follows the pointer live while the bar is dragged.
- Devices are enumerated from Windows on every press instead of being listed in
  the config; the cycle is ordered by device name.
- Volume memory is keyed on the endpoint id, so renaming a device keeps its level.
- Optional include/exclude filters for both directions.
- `--diagnose` writes a report of every endpoint and whether its level is adjustable.

## v0.1.0 - 2026-12-22

First release.

- Global hotkey (default `Ctrl+Alt+F10`) cycles the default output device.
- Per-device volume memory: each device returns to its own last level.
- Interactive overlay above the taskbar: hover holds it, click the device name
  to switch back, drag or click the volume bar to set that device's level.
- The overlay never takes focus (`WS_EX_NOACTIVATE`), never shows a console,
  never adds a taskbar button, and is fully gone after the fade.
- Runs at logon through a scheduled task; one instance only.
- Config in `AudioSwitcher.ini`, volume memory in `state.ini`, both plain text.

