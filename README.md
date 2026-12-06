# Auther — Native Windows Desktop-Reading AI Agentic Companion

Auther is a native **.NET 10 + WinUI 3 + Direct3D11 + ONNX** Windows desktop companion for effortless desktop reading, natural voice conversation, visual screen guidance, interactive 3D explainers, and multi-step autonomous background agents — with **zero paywall**, **100% local studio neural voices**, **universal BYOK & local LLMs**, and **128+ open MCP app integrations**.

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-0078D4)
![Stack](https://img.shields.io/badge/stack-.NET%2010%20%C2%B7%20WinUI%203%20%C2%B7%20Direct3D11%20%C2%B7%20ONNX-512BD4)
![License](https://img.shields.io/badge/license-Apache%202.0-blue)

## Why Auther

Most desktop AI tools are cloud-only, paywalled, or bolted onto a browser tab. Auther runs natively on Windows, reads your actual screen (OCR + UI Automation + pixels), talks back in a studio neural voice, and can drive your desktop through safe, approval-gated tools — while staying fully offline-capable with local models and local voices.

- **Your keys, your models** — Ollama, LM Studio, llama.cpp, OpenAI, Gemini, OpenRouter, Groq, and **Alibaba Cloud Model Studio (Singapore/DashScope)** with chat, vision, TTS, and ASR.
- **Free tier friendly** — every cloud path has a local fallback (Kokoro TTS, Whisper.cpp STT, Ollama), so the app never hard-depends on a paid API.
- **Safe by default** — three safety modes, per-action approval toasts, and OS-mutation tools that ask before they act.

## Flagship Capabilities

- **Live Desktop Reading & Spotlight (100% Offline WinRT OCR)** — reads any visible window (Chrome, Edge, PDFs, Electron, VS Code, Notion, Slack) in ~100 ms, glides a warm golden spotlight bar line-by-line while reading aloud in studio neural voice, captures screen text straight into Ink Notes, and powers OCR-assisted clicking & highlighting across modern apps.
- **Multi-Engine Neural Voice Studio (30+ Voices)**
  - **Local Studio Neural (Default · Free · Offline)** — Kokoro-82M via ONNX with 14 curated voices and one-click audition cards.
  - **ElevenLabs HD (BYOK)** — `eleven_flash_v2_5` (~75 ms) & `eleven_multilingual_v2` with flagship voices + custom Voice ID.
  - **OpenAI / OpenAI-Compatible** — `gpt-4o-mini-tts`, `tts-1-hd`, local Kokoro-FastAPI/AllTalk, **and Alibaba DashScope** (`cosyvoice-v3`, `qwen3-tts`) endpoints.
  - **Windows System Fallback** — instant OneCore / SAPI5 voices.
- **Speech-to-Text** — local Whisper.cpp (offline, ~250–600 ms) by default, with optional cloud override: Groq `whisper-large-v3-turbo`, OpenAI `whisper-1`, or **Alibaba `qwen3-asr-flash`**.
- **Machined Liquid Gel Dynamic Island & Companion Cursor**
  - Calm 38 px top-center pill with animated live audio waveform bars, 1-click **Read Screen**, **Voice Talk**, **Floating Ink Notepad**, **Work Shelf**, and **Settings**.
  - Dark dot-grid studio dropdown with inline approval banners, live OCR context badge, quick-start chips, and glossy Ice-Blue Gel talk CTA.
  - VSync critically-damped spring Companion Cursor with soft radial glow that follows you, glides to targets, leads animated pen strokes, and writes onto notes.
- **Multi-Step ReAct Agents, Routines & Safety Guardrails**
  - Up to 5–6 multi-step tool/observation loops in both live voice (`OneBrainSession`) and background jobs (`AutonomousJobRunner`).
  - Persistent workspaces (`%LOCALAPPDATA%\Auther\Jobs\<id>\`), durable SQLite approval pauses across restarts, wake-coalesced **Scheduled Routines**, and 3 safety modes (`VoiceAuto`, `ConfirmEvery`, `TutorOnly`).
- **Floating Ink Notepad & DaVinci 3D Studio**
  - 7 pastel paper stocks, animated typewriter writing, **Read Aloud (`▶`)**, **Scan Screen (OCR)**, and Markdown export.
  - Interactive 3D HLSL explainer viewport with orbit, zoom, exploded view, and clickable part callouts.
- **128+ App Integrations & Universal Model Router**
  - Searchable 128-app MCP directory + custom `stdio`/HTTP MCP servers + signed Chrome extension bridge (native-messaging host auto-registered on install).
  - 1-click provider presets for **Ollama, LM Studio, OpenAI, Gemini, OpenRouter, Groq, and Alibaba Cloud (Singapore)** with Windows Credential Manager storage.
- **Native Windows System Tray** — right-click menu for instant wake, Read Screen, Ink Note, Work Shelf, Voice Studio, Settings, and Quit.

## Quick Start

1. **Build & install** (requires Visual Studio 2022+ with the Windows App SDK / WinUI 3 workload):

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\install-auther.ps1
   ```

   The script builds `Auther.slnx` (Release x64), runs the test suite, mirrors binaries to `%LOCALAPPDATA%\Auther\current`, updates Start Menu/Desktop shortcuts, and launches the app.

2. **Pick a brain** — Settings → Models → choose a preset (Ollama local is the zero-config offline option), paste an API key for cloud providers, and Save & Activate.

3. **Talk to your screen** — click the notch, or use the tray menu → Read Screen / Voice Talk.

## Repository Layout

| Path | Purpose |
|---|---|
| `src/Auther.App` | WinUI 3 shell — notch, settings, windows, overlays |
| `src/Auther.Core` | OneBrain session, LLM router, dictation, MCP client, browser bridge |
| `src/Auther.Platform` | WASAPI audio, Win32 window/input helpers, OCR/screen capture |
| `src/Auther.Agents` | Autonomous job runner, routine scheduler |
| `src/Auther.Contracts` | Shared DTOs, enums, tool schemas |
| `src/Auther.Drawing` / `Auther.Drawing3D` | Ink overlay + HLSL 3D explainer |
| `src/Auther.BrowserHost` | Chrome native-messaging host |
| `browser-extension/` | MV3 Chrome extension (task tabs, snapshots, proof screenshots) |
| `tests/Auther.Tests` | Unit + live OCR test suite (104 tests) |
| `scripts/install-auther.ps1` | One-command build → test → install → launch |

## Build, Test & Run (manual)

```powershell
# Build Release x64 (VS MSBuild required for WinUI 3 PRI generation)
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\amd64\MSBuild.exe" Auther.slnx /t:Restore /p:Platform=x64
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\amd64\MSBuild.exe" Auther.slnx /p:Configuration=Release /p:Platform=x64 /m

# Tests
dotnet test tests/Auther.Tests/Auther.Tests.csproj -p:Platform=x64 -c Release --no-build

# Launch
.\src\Auther.App\bin\x64\Release\net10.0-windows10.0.22621.0\Auther.App.exe
```

## Configuration & Privacy

- API keys are stored in **Windows Credential Manager** — never in config files or the repo.
- Screen context is captured on demand per turn; OCR text is only injected for explicit read requests.
- All data lives under `%LOCALAPPDATA%\Auther` (SQLite DB, job workspaces, bridge token).

## License

Auther is open source under the [Apache License 2.0](LICENSE). See [NOTICE](NOTICE) for attribution. You're free to use, modify, and distribute it — including commercially — as long as you preserve the license and NOTICE.

## Contributing

Issues and PRs welcome. Please keep changes focused, match the existing compact C# style, and run `scripts\install-auther.ps1` (or at least `dotnet test`) before submitting.
