---
name: run-clarify-windows
description: Build, test, launch, screenshot, and drive the Clarify Windows app (WPF/.NET 8) from WSL. Use when asked to run, start, build, test, screenshot, or trigger the Clarify Windows desktop app / overlay.
---

# Run Clarify (Windows)

Clarify Windows is a **WPF / .NET 8** desktop app: a system-tray utility with a global hotkey
(default **Ctrl+Shift+Space**) that captures selected text and shows a streaming explanation in a
floating overlay. There is **no main window** — just a tray icon.

**WPF is Windows-only — it cannot run under Linux/xvfb.** This skill is driven from WSL but acts on
the **Windows host**: it builds/tests with the *Windows* .NET SDK (`dotnet.exe`), launches/stops the
real `.exe`, and uses PowerShell for screenshots and hotkey injection. The harness is
`.claude/skills/run-clarify-windows/driver.sh`.

> Paths below are relative to the unit root `ClarifyWindows/`. Run the driver from there.

## Prerequisites

No `apt-get` — everything goes through WSL↔Windows interop, which must be available:

- **Windows .NET 8 SDK** at `/mnt/c/Program Files/dotnet/dotnet.exe` (override with `DOTNET=`).
- WSL interop tools on PATH: `cmd.exe`, `powershell.exe`, `taskkill.exe`, `tasklist.exe`, `wslpath`.
- An interactive **Windows desktop session** (needed for the GUI, screenshots, and hotkey).
- For a real explanation to stream: an API key in Settings or the `OPENAI_API_KEY` env var.

## Run (agent path) — use the driver

```bash
cd ClarifyWindows
.claude/skills/run-clarify-windows/driver.sh build   # stop instance + build (Debug), 0 errors
.claude/skills/run-clarify-windows/driver.sh test    # xUnit suite -> 36/36 pass
.claude/skills/run-clarify-windows/driver.sh run      # launch (tray icon; no window opens)
.claude/skills/run-clarify-windows/driver.sh shot     # screenshot primary screen -> tmp_screenshot.png
.claude/skills/run-clarify-windows/driver.sh stop     # kill all instances
```

`shot` writes a PNG (default `tmp_screenshot.png` in the unit root; pass a path to override) — read
it back to inspect. Because the app is a **tray app**, `run` + `shot` shows the desktop, *not* a
Clarify window. To see the actual overlay UI, trigger it:

```bash
.claude/skills/run-clarify-windows/driver.sh trigger  # fire hotkey on a text selection -> tmp_overlay.png
```

`trigger` opens Notepad with sample text, selects it, fires **Ctrl+Shift+Space** via `keybd_event`, waits for
the overlay to open and stream, then screenshots to `tmp_overlay.png`. Confirm it fired by checking the
log (see Gotchas) for `Capture succeeded` / `Streaming ... response`.

`build` + `test` + `run` + `shot` in one shot:

```bash
.claude/skills/run-clarify-windows/driver.sh all
```

## Run (human path, native Windows)

On a Windows shell (not WSL) there's a convenience script:

```powershell
cd ClarifyWindows
./build.ps1 -Run      # build + test, then launch
```

Useless headless — it just spawns the tray app and returns.

## Gotchas (battle scars)

- **A running instance locks the output `.exe`** → builds fail with `MSB3027`/`MSB3021`. Always stop
  before building; `driver.sh build` does this (`taskkill.exe /F /IM Clarify.exe; sleep 2`).
- **Tray app, no window.** Launching shows only a tray icon. Don't expect a window in `shot`; use
  `trigger` (overlay) or open Settings from the tray menu manually.
- **Overlay needs the global hotkey + a foreground text selection.** `trigger` injects Ctrl+Shift+Space
  (the default), but:
  - **Only one instance may hold the hotkey.** If multiple `Clarify.exe` are running, later ones log
    `Hotkeys registered: False` and the keystroke falls through to the foreground app (no overlay). Fix:
    `driver.sh stop` then `run` exactly one instance; confirm `Hotkeys registered: True` in the log.
  - **The active hotkey comes from saved settings**, not this default — an existing
    `%LOCALAPPDATA%\Clarify\settings.json` keeps whatever hotkey was configured. Reset it in Settings or
    match `trigger` to it if the overlay doesn't open.
  - **It captures whatever text is selected in the *foreground* window.** `AppActivate('Notepad')` is
    unreliable — focus may stay on a browser/Discord, so the captured text (and explanation) may not be
    Notepad's. The overlay still opens; only the source text differs.
  - **Needs an API key** or the overlay shows an error/permission state instead of an explanation.
- **Logs are the source of truth** for "did it fire / which model/voice ran":
  `/mnt/c/Users/<you>/AppData/Local/Clarify/logs/clarify-YYYY-MM-DD.log`
  (Windows: `%LOCALAPPDATA%\Clarify\logs\`). Settings/history JSON live in `%LOCALAPPDATA%\Clarify\`.
- **`dotnet build` must be the Windows SDK** (`dotnet.exe`), not a Linux `dotnet` — the target is
  `net8.0-windows` (WPF), which the Linux SDK can't build.

## Troubleshooting

| Symptom | Fix |
|---|---|
| `MSB3027`/`MSB3021` "being used by another process" | `driver.sh stop` first (build already does this). |
| `trigger` opened Notepad but no overlay | Check the log for `Hotkey pressed`/`Capture succeeded`. If `Hotkeys registered: False`, kill all instances and `run` one. |
| Overlay shows an error, not an explanation | No/invalid API key — set it in Settings or `OPENAI_API_KEY`. |
| `shot`/`trigger` produce nothing | No interactive Windows desktop session (e.g. headless/SSH-only) — PowerShell screen capture needs one. |
