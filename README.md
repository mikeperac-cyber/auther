# Auther — Native Windows Desktop-Reading AI Agentic Companion

Auther is a native **.NET 10 + WinUI 3 + ONNX** Windows desktop companion for effortless desktop reading, natural voice conversation, visual screen guidance, interactive 3D explainers, and multi-step autonomous background agents — with **zero paywall**, **100% local studio neural voices**, **universal BYOK & local LLMs**, and a **128-app integration directory**.

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-0078D4)
![Stack](https://img.shields.io/badge/stack-.NET%2010%20%C2%B7%20WinUI%203%20%C2%B7%20ONNX-512BD4)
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
- **Voice that acts** — if Ollama is installed locally, Auther starts it when needed and selects a tool-capable model (Ollama's `qwen2.5vl:7b` is vision-only today, so the app prefers a model that supports tools such as `qwen3.5:4b`). Models without native function calling are given a `<tool_call>` text protocol so they can still call tools. An approval-gated voice turn continues its ReAct loop after you approve or cancel.
- **Machined Liquid Gel Dynamic Island & Companion Cursor**
  - Calm 38 px top-center pill with animated live audio waveform bars, 1-click **Read Screen**, **Voice Talk**, **Floating Ink Notepad**, **Work Shelf**, and **Settings**.
  - Dark dot-grid studio dropdown with inline approval banners, live OCR context badge, quick-start chips, and glossy Ice-Blue Gel talk CTA.
  - VSync critically-damped spring Companion Cursor with soft radial glow that follows you, glides to targets, leads animated pen strokes, and writes onto notes.
- **Multi-Step ReAct Agents, Routines & Safety Guardrails**
  - Multi-step tool/observation loops in both live voice (`OneBrainSession`, up to 8 rounds) and background jobs (`AutonomousJobRunner`, up to 6 rounds), with job exceptions always landing in a terminal state and a startup sweep for interrupted jobs.
  - Persistent workspaces (`%LOCALAPPDATA%\Auther\Jobs\<id>\`), durable SQLite approval pauses across restarts, wake-coalesced **Scheduled Routines**, and 3 safety modes (`VoiceAuto`, `ConfirmEvery`, `TutorOnly`).
- **Floating Ink Notepad & DaVinci 3D Studio**
  - 7 pastel paper stocks, animated typewriter writing, **Read Aloud (`▶`)**, **Scan Screen (OCR)**, and Markdown export.
  - Interactive 3D explainer viewport (CPU-painted XAML polygons on a Canvas) with orbit, zoom, exploded view, and clickable part callouts.
- **128-App Integration Directory & Universal Model Router**
  - Searchable 128-entry directory — 90 entries are MCP-capable servers (79 HTTP + 11 stdio), 20 are Chrome Bridge browser apps and 18 are native integrations. Custom `stdio`/HTTP MCP servers are supported; connected MCP tools are listed in the model's context. The Chrome extension currently exposes `tabs`, `open`, `snapshot`/`extract` and `screenshot`.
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
| `src/Auther.Platform` | Audio (NAudio WinMM WaveIn/WaveOut), Win32 window/input helpers, WinRT OCR, GDI screen capture (`Graphics.CopyFromScreen`) |
| `src/Auther.Agents` | Autonomous job runner, routine scheduler |
| `src/Auther.Contracts` | Shared DTOs, enums, tool schemas |
| `src/Auther.Drawing` / `Auther.Drawing3D` | Ink overlay + 3D scene/mesh math; the 3D viewport is painted as XAML polygons |
| `src/Auther.BrowserHost` | Chrome native-messaging host |
| `browser-extension/` | MV3 Chrome extension (task tabs, snapshots, proof screenshots) |
| `tests/Auther.Tests` | xUnit suite (190 tests) — pure logic and fakes; the OCR/Whisper live checks return early when the optional Windows service/model is missing (`AUTHER_SKIP_LIVE_AUDIO=1` skips audio) |
| `scripts/install-auther.ps1` | One-command build → test → install → launch |
| `scripts/smoke-studio.ps1` | UI smoke check: launches the app with `--smoke-studio` and verifies the 3D Studio window opens (quit any running Auther first) |

## Build, Test & Run (manual)

```powershell
# Build Release x64 (VS MSBuild required for WinUI 3 PRI generation)
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\amd64\MSBuild.exe" Auther.slnx /t:Restore /p:Platform=x64
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\amd64\MSBuild.exe" Auther.slnx /p:Configuration=Release /p:Platform=x64 /m

# Tests
dotnet test tests/Auther.Tests/Auther.Tests.csproj -p:Platform=x64 -c Release --no-build

# Launch
.\src\Auther.App\bin\x64\Release\net10.0-windows10.0.22621.0\Auther.App.exe

# UI smoke check (quit any running Auther first)
powershell -ExecutionPolicy Bypass -File scripts\smoke-studio.ps1
```

## Configuration & Privacy

- API keys are stored in **Windows Credential Manager** — never in config files or the repo.
- Screen context is captured on turns that need it (and a warm OCR snapshot is refreshed about every 20 s while idle); OCR text is only injected into the model prompt for explicit read requests. Auther hides its own visible windows while capturing.
- All data lives under `%LOCALAPPDATA%\Auther` (SQLite DB, job workspaces, bridge token).

## License

Auther is open source under the [Apache License 2.0](LICENSE). See [NOTICE](NOTICE) for attribution. You're free to use, modify, and distribute it — including commercially — as long as you preserve the license and NOTICE.

## Contributing

Issues and PRs welcome. Please keep changes focused, match the existing compact C# style, and run `scripts\install-auther.ps1` (or at least `dotnet test`) before submitting.
