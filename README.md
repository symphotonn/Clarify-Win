<img src="docs/images/icon.png" width="96" alt="Clarify icon: a white cat whose head is a speech bubble, above a highlighted word">

# Clarify for Windows

Select text in any app, press a shortcut, and get a plain-language explanation in a small
floating window, without leaving what you're reading.

Free and open source, for Windows 10 and 11 (64-bit). Works with Google Gemini (free key),
OpenAI, Anthropic Claude, OpenRouter or a model on your own PC. In English, French, Japanese and
Chinese, and it answers in your language.

<p>
  <img src="docs/images/word.png" width="420" alt="Clarify explaining the word “ubiquitous”: its pronunciation, meaning and an example">
  <img src="docs/images/chat.png" width="420" alt="A follow-up chat about a passage, in the dark theme">
</p>

## Try it in 2 minutes

1. **[Download Clarify for Windows](https://github.com/symphotonn/Clarify-Win/releases/latest/download/Clarify-Windows-Setup.exe)** and run it.
   Windows may say **“Windows protected your PC”**, because the installer isn't code-signed:
   click **More info → Run anyway**. It installs for your user only, with no admin rights and
   nothing else to install.
2. In the guide that opens, click **Get free key**. Sign in with Google, choose
   **Create API key** and copy it. Google's Gemini key is free and needs no card.
3. Paste the key in the guide. Clarify recognizes it and checks it.
4. A word in the guide is already selected: press **Ctrl+Shift+Space**. Now do the same in
   any app.

<img src="docs/images/guide.png" width="400" alt="The “Welcome to Clarify” guide: get a free key and paste it, then try the shortcut on a sample sentence">

Clarify runs in the system tray, near the clock. Right-click its icon for Settings, History and
**How to use Clarify**. Prefer no installer? The `.zip` on the
[latest release](https://github.com/symphotonn/Clarify-Win/releases/latest) is a portable copy:
unzip it and run `Clarify.exe`.

### Using another AI service

You can paste a key from OpenAI, Anthropic Claude or OpenRouter in the guide too: Clarify
recognizes it by how it starts. To pick a model, or to use another service, open
**Settings → AI**:

| Provider | Get a key | Default model |
| --- | --- | --- |
| Google Gemini (free tier) | [aistudio.google.com](https://aistudio.google.com/apikey) | gemini-3.5-flash-lite |
| OpenAI | [platform.openai.com](https://platform.openai.com/api-keys) | gpt-4o-mini |
| Anthropic Claude | [platform.claude.com](https://platform.claude.com/keys/api-keys) | claude-haiku-5-5 |
| OpenRouter (many companies' models) | [openrouter.ai](https://openrouter.ai/keys) | openai/gpt-4o-mini |
| Custom | any OpenAI-compatible service, such as Ollama or LM Studio; set its address under **Advanced** | |

## What you can do

| | |
| --- | --- |
| **Ctrl+Shift+Space** | Explain the selected text |
| **Ctrl+Alt+Space** | Snip part of the screen and explain it (charts, formulas, images) |
| **Ctrl+Shift+F** | Type a word or phrase and look it up |
| **Ctrl+Shift+V** | Explain the text you copied, in any app |
| **1–9** or the tabs | Switch between Explain, Simplify, Summarize and your own modes |
| **Enter** | Ask follow-up questions in a chat |
| Select words in a looked-up passage | Press **Enter** (or the search icon) to explain just those words in context |
| Select text in an answer | Click **Ask** to quote it in a follow-up question |
| **Ctrl+C** | Copy the explanation, or just the part you selected |
| 🔈 / **Read answer** | Hear the selected word, or have the answer read aloud |
| Drag an empty spot | Move the window |
| Drag an edge or corner | Resize the window: it fits the answer up to the height you drag it to |
| **Ctrl + mouse wheel** | Make the text bigger or smaller (also in Settings → Appearance) |
| 📌 | Pin the window so it stays put for your next lookups |
| **Esc** | Close the window, or leave the chat |

<p>
  <img src="docs/images/passage.png" width="420" alt="A passage from a paper explained in plain words">
  <img src="docs/images/quick-search.png" width="420" alt="Quick search: a box to type a word or phrase">
</p>

## Settings

Changes apply as you make them. The pages:

- **General**: start with Windows, the interface language (English, French, Japanese, Simplified
  Chinese), update notices.
- **AI**: provider, key and model; answer length (short, normal, detailed); answer language; use the
  text around your selection.
- **Appearance**: theme (System, Light, Dark Violet, Warm Cream), text size, where quick search
  opens, reset the window's size and position.
- **Voice**: a free device voice or a cloud voice, speed, read answers aloud automatically.
- **Modes**: edit Explain, Simplify and Summarize, or add your own. Each mode is an instruction you
  write in plain words, such as “give the pronunciation, the meaning and one example”.
- **Shortcuts**: change any shortcut, or turn off the ones you don't use.
- **Privacy**: keep or clear the history, and what is sent where.
- **About**: version, check for updates, logs, report a problem, reset all settings.

<img src="docs/images/settings.png" width="560" alt="Settings, AI page: provider, API key, model, answer length, answer language">

## What it costs

Clarify is free. You pay your API provider for what you use. A lookup is short, so with a small
model such as `gpt-4o-mini` it typically costs a small fraction of a cent, and Google Gemini has a
free tier. Reading aloud with a device voice is free; cloud voices are billed by your provider.

## Privacy

- When you press the shortcut, Clarify sends the selected text to the AI provider you chose. With
  **Use surrounding context** on (the default), it also sends some of the text around it and the
  app name and window title, so the answer fits how the text is used.
- It connects only to that provider, plus the cloud voice service if you choose one, and once a day
  to GitHub to see whether a newer version is out (it asks for the latest release and sends nothing
  about you; turn it off in Settings → General). There are no analytics or telemetry.
- Settings, history (the last 20 lookups; can be turned off or cleared) and logs stay on your PC in
  `%LOCALAPPDATA%\Clarify\`. Your API keys are stored there encrypted with Windows (DPAPI), so only
  your Windows account on this PC can read them. Uninstalling removes this folder.
- Some apps don't expose selected text directly. There Clarify copies the selection itself and then
  puts back whatever was on your clipboard before, including images and files.

## Troubleshooting

- **The shortcut does nothing.** Another app (or another copy of Clarify) may already be using it.
  Clarify tells you at startup; choose another one in Settings → Shortcuts.
- **An error appears instead of an answer.** The message includes your provider's reason (for
  example an invalid key, a wrong model name, or no credit left).
- **"The AI service is busy right now".** Free models are sometimes overloaded. Clarify already
  tried again twice; wait a moment, or choose another model in Settings → AI.
- **"General meaning" appears under the word.** That app didn't share the text around your
  selection, so Clarify gave the word's usual meaning. Select the whole sentence instead to get an
  answer that fits it. (When the window title names the document, such as a book in Zotero, Clarify
  uses it to pick the right sense.)
- **"No selected text found".** Some apps don't let Clarify read their selection. Copy the text in
  the app as usual and press **Ctrl+Shift+V**, which works in any app that can copy. In a terminal,
  a program that takes over the mouse leaves the terminal with nothing selected: Clarify still works
  when the program copies its selection (Claude Code does); otherwise hold Shift while you drag.
- **A Clarify shortcut gets in the way in another app** (for example Ctrl+Shift+V for pasting
  plain text). While Clarify runs, its shortcuts work in every app. Change or turn them off in
  Settings → Shortcuts.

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
docs/images/      Screenshots used in this README
.github/          Release workflow: builds the installer and zip for each version tag
```

## Feedback

Found a bug or have an idea? [Open an issue](https://github.com/symphotonn/Clarify-Win/issues/new/choose)
(or Settings → About → **Report**). A short description and, for a bug, today's log from
Settings → About → Logs help most. The log never contains your API key or the text you selected.

## License

[MIT](LICENSE) © 2026 symphotonn
