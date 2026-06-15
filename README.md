# Clarify for Windows

Select text anywhere, press a hotkey, get a clear explanation in a floating overlay.

This is the **Windows** edition of Clarify, built with **C# / WPF on .NET 8**. The original
**macOS** version lives in a separate repository: https://github.com/symphotonn/Clarify

## Features

- **System-tray app** — no main window, just a tray icon (Settings / History / Quit).
- **Global hotkey** (default **Ctrl+Shift+Space**) captures the selected text and opens a floating
  overlay with a streaming explanation. A second hotkey (**Ctrl+Alt+Space**) captures a screenshot
  region for vision-based explanations.
- **Layered text capture**: UI Automation `TextPattern` → `ValuePattern` → clipboard fallback.
- **Customizable reader modes** — Explain / Simplify / Summarize out of the box, plus your own
  (rename, reorder, edit the prompt + length, set a default). Up to 5 show as overlay tabs;
  the rest collapse into a themed "More" menu. Edit them in Settings → Manage Modes.
- **Completion quality gate** that detects and repairs truncated responses.
- **Follow-up chat** — press **Enter** from a result to ask follow-up questions.
- **Read aloud** — a speaker icon pronounces the selected word/phrase; **Hear** reads the
  explanation. Choose a **device voice** (free, offline) or a **cloud voice (OpenAI-compatible)**
  with its own endpoint/key, independent of the text model.
- **Bring your own model/endpoint** — point at any OpenAI-compatible API (OpenAI, Azure, OpenRouter,
  Ollama, LM Studio) via Settings → **API Base URL**.
- **Themes**: System, Light, Dark Violet, Warm Cream.
- **Local history** of recent captures (reopen / copy / clear), stored on-device only.

## Requirements

- Windows 10/11
- [.NET 8 SDK](https://dotnet.microsoft.com/download) with the Windows desktop workload
- An API key for an OpenAI-compatible service

## Build & run

```powershell
cd ClarifyWindows
dotnet build           # or: ./build.ps1 -Run   (build + test, then launch)
dotnet test            # run the unit suite
```

Then launch `Clarify.exe` from `Clarify/bin/Debug/net8.0-windows/`. A tray icon appears; select
text in any app and press **Ctrl+Shift+Space**.

> Building/driving from WSL? See `.claude/skills/run-clarify-windows/` — a driver script that builds,
> tests, launches, screenshots, and triggers the overlay against the Windows host.

## Configuration

Set your API key (and optionally model / base URL / voice) in **Settings**, reached from the tray
icon. Environment-variable fallbacks are also honored:

- `OPENAI_API_KEY` — API key
- `CLARIFY_MODEL` — model name (default `gpt-4o-mini`)
- `CLARIFY_BASE_URL` — API base URL (default `https://api.openai.com/v1`)

Settings and history are stored as JSON under `%LOCALAPPDATA%\Clarify\`.

## Keyboard shortcuts

| Key | Action |
| --- | --- |
| **Ctrl+Shift+Space** | Capture selected text → explain |
| **Ctrl+Alt+Space** | Capture a screenshot region → explain |
| **Enter** | Enter follow-up chat from a result |
| **Ctrl+C** | Copy the explanation |
| **1–9** | Switch reader mode |
| **Esc** | Dismiss the overlay / exit chat |

## Known limitations

- Some apps fall back to clipboard capture when UI Automation text patterns aren't exposed, so
  results can be less grounded there.
- OCR capture is not implemented (screenshot path uses vision instead).

## Project layout

```
Clarify/            WPF app (Models, Services, ViewModels, Views, Theme, Utilities)
Clarify.Tests/      xUnit tests
build.ps1           build + test + (optional) launch
.claude/skills/     run-skill: build/test/launch/screenshot driver (WSL → Windows)
```
