# Clarify for Windows

Select text in any app, press a shortcut, and get a plain-language explanation in a small
floating window, without leaving what you're reading.

<p>
  <img src="docs/images/overlay.png" width="380" alt="Clarify explaining the word “ubiquitous” in a floating window">
  <img src="docs/images/chat.png" width="380" alt="A follow-up chat about the selected sentence, in the dark theme">
</p>

## Install

1. Download **`Clarify-Windows-<version>-Setup.exe`** from the
   [latest release](https://github.com/symphotonn/Clarify-Win/releases/latest).
   (Prefer no installer? The `.zip` next to it is a portable copy: unzip and run `Clarify.exe`.)
2. Run it. Windows may show **“Windows protected your PC”**, because the installer isn't
   code-signed. Click **More info → Run anyway**.
3. That's it: it installs for your user only (no admin rights) and needs nothing else, not even .NET.

Clarify runs in the system tray. Right-click its icon for Settings, History and Quit.

## Get started

1. On first launch Clarify opens **Settings**. Choose a provider and paste its API key:

   | Provider | Get a key | Default model |
   | --- | --- | --- |
   | OpenAI | [platform.openai.com](https://platform.openai.com/api-keys) | gpt-4o-mini |
   | Anthropic Claude | [platform.claude.com](https://platform.claude.com/keys/api-keys) | claude-haiku-5-5 |
   | Google Gemini (has a free tier) | [aistudio.google.com](https://aistudio.google.com/apikey) | gemini-3.5-flash-lite |
   | OpenRouter (many companies' models) | [openrouter.ai](https://openrouter.ai/keys) | openai/gpt-4o-mini |
   | Custom | any OpenAI-compatible service, such as Ollama or LM Studio; set its address under **Advanced** | |

   Press **Test** to check the key. A lookup costs a fraction of a cent with the default models.
   Google may use requests on Gemini's free tier to improve its products.
2. Select some text in any app and press **Ctrl+Shift+Space**.

## What you can do

| | |
| --- | --- |
| **Ctrl+Shift+Space** | Explain the selected text |
| **Ctrl+Alt+Space** | Snip part of the screen and explain it (charts, formulas, images) |
| **Ctrl+Shift+F** | Type a word or phrase and look it up |
| **Ctrl+Shift+V** | Explain the text you copied, in any app |
| **1–9** or the tabs | Switch between Explain, Simplify, Summarize and your own modes |
| **Enter** | Ask follow-up questions in a chat |
| Select text in an answer | Click **Ask** to quote it in a follow-up question |
| **Ctrl+C** | Copy the explanation, or just the part you selected |
| 🔈 / **Read answer** | Hear the selected word, or have the answer read aloud |
| Drag an empty spot | Move the window |
| Drag an edge or corner | Resize the window: it fits the answer up to the height you drag it to (double-click the top strip, beside the lookup field, to reset) |
| **Ctrl + mouse wheel** | Make the text bigger or smaller |
| 📌 | Pin the window so it stays put for your next lookups |
| **Esc** | Close the window, or leave the chat |

In **Settings** you can also create and edit modes (each is a prompt you write), choose the
answer language, pick a theme (System, Light, Dark Violet, Warm Cream), choose a voice, set the
shortcuts, and start Clarify with Windows. The interface is available in English, French,
Japanese and Simplified Chinese.

## What it costs

Clarify is free. You pay your API provider for what you use. A lookup is short, so with a small
model such as `gpt-4o-mini` or `gpt-5.4-mini` it typically costs a small fraction of a cent.
Reading aloud with a device voice is free; cloud voices are billed by your provider.

## Privacy

- When you press the shortcut, Clarify sends the selected text to the API you configured. With
  **Use context** on (the default), it also sends some of the surrounding text and the app name
  and window title, so the answer fits how the text is used.
- It connects only to the API set in Settings, plus the cloud voice service if you choose one,
  and once a day to GitHub to see whether a newer version is out (it asks for the latest release
  and sends nothing about you; turn it off in Settings). There are no analytics or telemetry.
- Settings, history (the last 20 lookups; can be turned off) and logs stay on your PC in
  `%LOCALAPPDATA%\Clarify\`. Your API keys are stored there encrypted with Windows (DPAPI), so
  only your Windows account on this PC can read them; copied to another PC, the settings ask for
  the key again. Uninstalling removes this folder.
- Some apps don't expose selected text directly. There Clarify copies the selection itself and then
  puts back whatever was on your clipboard before, including images and files.

## Troubleshooting

- **The shortcut does nothing.** Another app (or another copy of Clarify) may already be using it.
  Clarify tells you at startup and offers to open Settings to choose another shortcut.
- **An error appears instead of an answer.** The message includes your provider's reason (for
  example an invalid key, a wrong model name, or no credit left).
- **Answers in some apps ignore the surrounding text.** Those apps don't share it, so Clarify can
  only use the selection. It says so under the selected text when that matters.
- **"No selected text found".** Some apps don't let Clarify read their selection. Copy the text
  in the app as usual and press **Ctrl+Shift+V**, which works in any app that can copy. In a
  terminal, a program that takes over the mouse leaves the terminal with nothing selected: Clarify
  still works when the program copies its selection (Claude Code does); otherwise hold Shift while
  you drag.
- **Ctrl+Shift+V no longer pastes as plain text.** While Clarify runs, its shortcuts work in every
  app. Choose different ones in Settings → Shortcuts if they get in the way.

## Build from source

Requirements: Windows 10/11 and the [.NET 8 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build             # build
dotnet test              # run the tests
.\build.ps1 -Run         # build, test, then launch Clarify
```

`Clarify.exe` is then in `Clarify/bin/Debug/net8.0-windows/`. The API settings can also come from
environment variables: `OPENAI_API_KEY`, `CLARIFY_MODEL` (default `gpt-4o-mini`) and
`CLARIFY_BASE_URL` (default `https://api.openai.com/v1`).

```
Clarify/          WPF app (Models, Services, ViewModels, Views, Theme, Utilities)
Clarify.Tests/    xUnit tests
installer/        Inno Setup script for the installer
.github/          Release workflow: builds the installer and zip for each version tag
```

## License

[MIT](LICENSE) © 2026 symphotonn
