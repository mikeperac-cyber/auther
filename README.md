# Auther — Native Windows Desktop-Reading AI Agentic Companion

Auther is a native **.NET 10 + WinUI 3 + Direct3D11 + ONNX** Windows desktop companion engineered for effortless desktop reading, ultra-natural voice conversation, visual screen guidance, interactive 3D explainers, and multi-step autonomous background agents—with **zero paywall**, **100% local studio neural voices**, **universal BYOK & local LLMs**, and **128+ open MCP app integrations**.

## Flagship Capabilities
- **Live Desktop Reading & Spotlight (100% Offline WinRT OCR)**: Reads any visible window (Chrome, Edge, PDFs, Electron, VS Code, Notion, Slack) in ~100 ms, glides a warm golden spotlight bar line-by-line while reading aloud in studio neural voice, captures screen text straight into Ink Notes, and powers OCR-assisted clicking & highlighting across modern apps.
- **Multi-Engine Neural Voice Studio (30+ Voices)**:
  - **Local Studio Neural (Default · Free · Offline)**: Powered by **Kokoro-82M (`KokoroSharp.CPU`)** with **14 curated voices** (*Heart, Auther Velvet, Bella, Nicole, Sarah, Nova, Sky, Michael, Auther Atlas, Fenrir, Adam, Puck, Emma, George*) and one-click audition cards.
  - **ElevenLabs HD (BYOK)**: `eleven_flash_v2_5` (~75 ms) & `eleven_multilingual_v2` with 7 flagship voices + custom Voice ID.
  - **OpenAI / Local API**: `gpt-4o-mini-tts` (with custom voice style instructions), `tts-1-hd`, or local Kokoro-FastAPI/AllTalk endpoints.
  - **Windows System Fallback**: Instant OneCore / SAPI5 voices.
- **Machined Liquid Gel Dynamic Island & Companion Cursor**:
  - Calm 38 px top-center pill with animated live audio waveform bars, 1-click **Read Screen**, **Voice Talk**, **Floating Ink Notepad**, **Work Shelf**, and **Settings**.
  - Dark dot-grid studio dropdown with inline approval banners, live OCR context badge, quick-start chips, and glossy Ice-Blue Gel talk CTA.
  - VSync critically-damped spring Companion Cursor with soft radial glow that follows you, glides to targets, leads animated pen strokes, and writes onto notes.
- **Multi-Step ReAct Agents, Routines & Safety Guardrails**:
  - Up to 5–6 multi-step tool/observation loops in both live voice (`OneBrainSession`) and background jobs (`AutonomousJobRunner`).
  - Persistent workspaces (`%LOCALAPPDATA%\Auther\Jobs\<id>\`), durable SQLite approval pauses across restarts, wake-coalesced **Scheduled Routines**, and 3 safety modes (`VoiceAuto`, `ConfirmEvery`, `TutorOnly`).
- **Floating Ink Notepad & DaVinci 3D Studio**:
  - 7 pastel paper stocks, animated typewriter writing, **Read Aloud (`▶`)**, **Scan Screen (OCR)**, and Markdown export.
  - Interactive 3D HLSL explainer viewport with orbit, zoom, exploded view, and clickable part callouts.
- **128+ App Integrations & Universal Model Router**:
  - Searchable 128-app MCP directory + custom `stdio`/HTTP MCP servers + Chrome extension bridge.
  - 1-click provider presets for **Ollama, LM Studio, OpenAI, Gemini, OpenRouter, and Groq** with Windows Credential Manager storage.
- **Native Windows System Tray**: Clean right-click menu for instant wake, Read Screen, Ink Note, Work Shelf, Voice Studio, Settings, and Quit.

## Build, Test & Run
```powershell
# Build Release x64 solution (requires VS Build Tools / MSBuild for WinUI 3 PRI generation)
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\amd64\MSBuild.exe" Auther.slnx /t:Restore /p:Platform=x64
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\amd64\MSBuild.exe" Auther.slnx /p:Configuration=Release /p:Platform=x64 /m

# Run automated unit test suite (19 tests)
dotnet test tests/Auther.Tests/Auther.Tests.csproj -p:Platform=x64 -c Release --no-build

# Launch Auther
.\src\Auther.App\bin\x64\Release\net10.0-windows10.0.22621.0\Auther.App.exe
```
