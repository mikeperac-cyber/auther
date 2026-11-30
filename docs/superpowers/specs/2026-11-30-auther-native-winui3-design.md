# Auther — Native WinUI 3 + Direct3D11 Flagship Design

**Date:** 2026-11-30  
**Status:** Ready for User Approval (Builder Check Completed)  
**Target Platform:** Windows 10/11 x64 (`net10.0-windows10.0.22621.0`, unpackaged WinUI 3 / Windows App SDK)

---

## 1. Intent & Why

Auther is a native Windows AI desktop companion built to **match HeyClicky v1.1.7 in visual craft, responsiveness, and desktop depth—and surpass it in openness, intelligence, and power**.

The user explicitly rejected the legacy Tauri/React/Express prototype of Auther and chose a clean-slate **native .NET 10 + WinUI 3 + Direct2D/Direct3D11 (Vortice)** architecture modeled on HeyClicky's proven modular structure, while preserving the three core strengths of Auther that make it fundamentally more advanced and open than HeyClicky:
1. **Universal BYOK + Local Model Router** (zero paywall, unlimited OpenAI-compatible, Ollama, LM Studio, llama.cpp, Gemini, and Anthropic-compatible profiles, with Windows Credential Manager storage).
2. **Three Transparent Safety Modes** (`voice_auto`, `confirm_every`, `tutor_only`) governing every OS mutation, file write, and agent action.
3. **Normalized `0–1000` Coordinate + UIA Snapping Contract** for DPI-safe, multi-monitor targeting snapped to real Windows UI Automation controls.

---

## 2. Goals, Non-Goals, and Anti-Goals

### Goals
- **Match & surpass HeyClicky's 5 flagship pillars**:
  1. **Tactile "Ink & Paper + Gel" Design System & Arc Notch**: Hand-drawn wobbly-ink paper cards (paper grain, wash, stamps, edge-stack activity cards), translucent Gel controls, and a top-edge **Arc Notch** dock that stays unobtrusive until needed.
  2. **Native Direct2D/DirectComposition Pen-Stroke Overlay**: Zero-jank, click-through (`WS_EX_LAYERED | WS_EX_TRANSPARENT`) animated pen-stroke annotations with nib pose, procedural drawing sound foley, synced live captions, **scroll-following** page marks (`IScreenScrollFollower`), pinned/suggestion cards, and lesson playback + MP4 video recording.
  3. **DaVinci Studio 3D Engine (Vortice Direct3D11 + HLSL)**: Custom HLSL ink-and-seam outline shaders (`davinci_ink_and_seam`, studio baked environment lighting, contact/cut shadows), interactive 3D picking/exploding parts, 3D-anchored glowing callout labels, and **AI-generated 3D scene specs on demand** (going beyond static presets).
  4. **Self-Learning Dictation**: Tap-vs-hold hotkey state machine, WASAPI low-latency capture + local/cloud STT, personal vocabulary, **inserted-text memory** that detects manual edits after insertion to learn corrections automatically, and a searchable transcript archive.
  5. **OneBrain + Autonomous Background Agents, Work Shelf, Open MCP & Chrome Bridge**: Unified OneBrain context sharing across voice and background jobs; per-job persistent workspaces (`report.md`, `.auther/memory.md`, `output/`); scheduled routines with wake-awareness; an **open MCP client** (stdio + Streamable HTTP/SSE + OAuth loopback) to connect *any* MCP server; and a **signed-in Chrome bridge** operating in a dedicated task tab group with ref snapshots, batching, and proof screenshots.
- **Clean, modular C# codebase**: Every subsystem cleanly separated across 7 projects with unit/integration tests and zero monolithic God-files.
- **Preserve legacy code safely**: Move the existing Tauri/React/Express prototype into `legacy/` so nothing is lost while the root becomes the clean `.NET 10` solution (`Auther.sln`).

### Non-Goals
- No macOS or Linux port in v1 (Windows 10/11 x64 native only).
- No subscription paywall, billing/Stripe checkout, referral codes, or proprietary cloud lock-in.
- No browser-preview Express server (Auther is a true native Windows desktop application).

### Anti-Goals (Failure Conditions)
- **WebView-in-a-wrapper feel**: Do not fall back to wrapping a web app inside WebView2 for the overlay, 3D stage, or primary UI.
- **Stealing focus rudely**: The Arc Notch, ink notes, and drawing overlay must respect `NonRudeWindow` / `FullscreenGuard` rules—never stealing foreground focus when appearing or drawing.
- **Unverified claims by agents**: Background agents must never claim they sent/saved/posted something without a tool-confirmed result; destructive or external-send actions always obey the active safety mode.
- **Stale monolithic UI**: No single file > 800 lines; strict separation between contracts, platform P/Invoke, GPU rendering, AI orchestration, agent runtime, and WinUI views.

---

## 3. Approaches Considered

| Approach | Summary | Trade-offs | Decision |
|---|---|---|---|
| **A. Modular Tauri v2 + React/Three.js Upgrade** | Refactor existing React/Rust app in-place with SVG/Three.js GLSL shaders. | Fastest path to parity, keeps browser preview; stays constrained by WebView2 overlay memory/compositing. | Rejected by user (dissatisfied with current Auther base). |
| **B. Hybrid Rust D2D/D3D11 + Tauri Control Plane** | Native Rust Direct2D/D3D11 overlay paired with Tauri React panels. | Native overlay rendering, but splits UI across two stacks and high Rust COM complexity. | Rejected. |
| **C. Clean-Slate Native .NET 10 + WinUI 3 + Vortice D2D/D3D11** | Rebuild Auther natively in C#/.NET 10 mirroring HeyClicky's 7-assembly architecture, keeping only Auther's open BYOK/local router, safety modes, and 0–1000 UIA contract. | True native Windows compositor, Direct2D/Direct3D11 HLSL shaders, zero WebView overhead, clean architecture from day one. Higher initial scaffolding effort, offset by `.NET 10` SDK + VS toolchain already installed on host. | **Selected by user.** |

---

## 4. Constraints & Toolchain

- **SDK / Target**: `.NET 10` (`net10.0-windows10.0.22621.0`, `x64`, `WindowsAppSDKSelfContained` or unpackaged WinUI 3 with `WindowsPackageType=None`).
- **Host Verification**: Verified `.NET 10.0.404` & `.NET 11.0.100` SDKs and `Microsoft.WindowsDesktop.App` installed on Windows `10.0.26300`.
- **Core Packages**:
  - `Microsoft.WindowsAppSDK` (WinUI 3 + WinRT Composition)
  - `Vortice.Direct3D11`, `Vortice.Direct2D1`, `Vortice.DXGI`, `Vortice.D3DCompiler`, `Vortice.DirectWrite`, `Vortice.MediaFoundation` (GPU 2D/3D rendering + MP4 recording)
  - `NAudio` (WASAPI microphone capture, audio playback, procedural sound mixing)
  - `System.Text.Json` (source-generated AOT-friendly JSON contexts)
  - `Microsoft.Data.Sqlite` (local memory, dictation vocabulary/corrections, job ledger, transcript archive)
  - `xUnit` (automated test suite in `Auther.Tests`)
- **Secrets**: Stored exclusively in Windows Credential Manager (`advapi32.dll` `CredWriteW`/`CredReadW`/`CredDeleteW`)—never plaintext in config files or git.

---

## 5. Solution & Assembly Architecture

Move legacy Tauri/React files into `legacy/` and structure the repository as a clean 9-project .NET solution (`Auther.sln`) plus a Manifest V3 Chrome extension (`browser-extension/`):

```text
Auther.sln
├── src/
│   ├── Auther.Contracts/     # Shared DTOs, 0–1000 geometry, tool schemas, safety modes, interfaces
│   ├── Auther.Platform/      # Win32 P/Invoke, global hotkeys, UIA tree + snapping, DXGI/WGC capture,
│   │                         # scroll-follower, WASAPI audio, Credential Manager, NonRudeWindow
│   ├── Auther.Drawing/       # Direct2D/DirectComposition overlay, animated pen strokes, nib pose,
│   │                         # live captions, scroll-following marks, drawing foley, MP4 recorder
│   ├── Auther.Drawing3D/     # Vortice D3D11 DaVinci ink-and-seam HLSL shaders, studio lighting,
│   │                         # mesh/curve builder, 3D picking, glowing 3D labels, AI scene loader
│   ├── Auther.Core/          # OneBrain session, universal OpenAI/Ollama/Gemini LLM router,
│   │                         # voice companion + realtime adapter, self-learning dictation,
│   │                         # open MCP client, Chrome bridge server
│   ├── Auther.Agents/        # Autonomous job runner (resumable approval pauses), Work Shelf,
│   │                         # persistent job workspaces (report.md, .auther/memory.md, output/), routines
│   ├── Auther.BrowserHost/   # Lightweight Chrome Native Messaging Host executable bridging MV3 extension
│   └── Auther.App/           # WinUI 3 host: Arc Notch dock, Ink & Paper + Gel UI kit,
│                             # Edge-Stack cards, Floating Ink Notes, 3D Studio Card, Work Shelf, Settings
├── browser-extension/        # Manifest V3 Chrome extension (pinned key, task tab group, ref snapshots)
└── tests/
    └── Auther.Tests/         # Unit & contract tests across Contracts, Core, Dictation, Agents, Drawing3D math
```

---

## 6. Pillar-by-Pillar Design Specification

### Pillar 1: Tactile "Ink & Paper + Gel" Design System & Arc Notch (`Auther.App`)
- **Arc Notch Home Dock**: Always-on-top, non-focus-stealing (`WS_EX_NOACTIVATE`) top-center translucent pill/arc that morphs smoothly across phases:
  - *Idle* (minimal resting bead/arc) → *Listening* (live audio waveform + transcript) → *Thinking* → *Drawing / Guiding* (live action caption + Esc interrupt) → *Agent Working* (live plan step pill + clickable Work Shelf peek).
- **Gel Control Kit**: Translucent frosted-glass buttons, icon pills, and segmented switches (`GelSurface`, `GelButton`, `GelIconButton`) for HUD/dock/settings chrome.
- **Ink & Paper Kit**: Procedural hand-drawn wobbly-ink SVG/Direct2D borders (`WobblyRect`), subtle paper-grain texture + watercolor wash backgrounds (`PaperStock`, `PaperGrain`, `PaperWash`), paper stamps/stickers, file chips, and **Edge-Stack Ink Cards** that fan neatly along the screen edge for notepads, checklists, and agent deliverables.
- **Non-Rude Windowing**: `FullscreenGuard` suppresses intrusive pop-ups during exclusive fullscreen apps/games; `NonRudeWindow` ensures cards and overlays never steal keyboard focus from the user's active app unless explicitly clicked.

### Pillar 2: Animated Pen-Stroke & Scroll-Following Overlay (`Auther.Drawing` + `Auther.Platform`)
- **DirectComposition / Direct2D Click-Through Canvas**: Full virtual-desktop transparent overlay (`WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW`) with dynamic per-rect hit-testing only for interactive pinned cards, close rings, and action buttons.
- **Animated Pen Strokes**: Every `draw_on_screen` primitive (`pointer`, `box`, `arrow`, `circle`, `freehand_path`, `highlight`) renders as a spring-animated hand-drawn pen stroke with a visible moving nib pose (`PenPose`), subtle organic jitter, and **procedural sound foley** (soft felt-tip / paper-scratch audio synthesized via WASAPI, toggleable).
- **Synced Live Captions**: Spoken/streamed explanation lines time-synced to stroke keyframes (`DrawingCaptionTiming`).
- **Scroll-Following Annotations (`IScreenScrollFollower`)**: Hooks mouse-wheel / UIA scroll-pattern deltas on the target window so drawn highlights, circles, and callout rings smoothly translate with scrolling content and fade out cleanly if scrolled off-screen.
- **Lesson Playback & MP4 Recording** `[Engineering Call]`: Record full composite guided lessons—capturing the live underlying desktop (`Windows.Graphics.Capture`, excluding the Arc Notch chrome via `WDA_EXCLUDEFROMCAPTURE`), compositing the Direct2D pen-stroke overlay + captions, and muxing WASAPI mic + TTS audio into MP4 via Media Foundation (`Mp4VideoWriter`). Also supports replaying structured `LessonPlaybackScript` timelines.

### Pillar 3: DaVinci Studio 3D Engine (`Auther.Drawing3D`)
- **Hosting Model** `[Engineering Call]`: Hosted inside a floating, resizable, draggable **Ink & Paper + Gel WinUI 3 `SwapChainPanel` Studio Card** (with pin-to-edge and pop-out support) so orbit/zoom/part-picking have clean pointer focus semantics and true studio floor/contact shadows without conflicting with the full-desktop click-through overlay.
- **Direct3D11 + HLSL Pipeline (Vortice)**:
  - `davinci_ink_and_seam.hlsl`: Screen-space normal/depth edge detection + crease/seam ink outlines giving 3D models a crisp Leonardo da Vinci sketchbook + studio maquette aesthetic.
  - `studio_ground.hlsl` & `studio_shadow.hlsl`: Soft studio floor with contact shadows and subtle environment irradiance (`studio_bake_environment`).
  - `davinci_picking.hlsl`: GPU ID-buffer picking so hovering/clicking any sub-part highlights it and opens its explanation.
- **3D-Anchored Glowing Labels (`LabelPlacement3D`)**: Projects 3D anchor points to 2D screen space with collision avoidance and subtle ink-leader lines.
- **Surpassing HeyClicky — Dynamic AI-Generated 3D Scenes**: In addition to built-in procedural presets (e.g. engine, CPU/GPU pipeline, neural network, anatomy, orbital mechanics), expose a `show_3d_explainer` tool schema accepting a declarative JSON scene graph (primitives, lathed/extruded curves via `CatmullRomCurve` + `EarClipping`, materials, exploded offsets, part annotations) so any LLM can synthesize bespoke interactive 3D explainers on the fly.

### Pillar 4: Self-Learning Dictation (`Auther.Core` + `Auther.Platform`)
- **Hotkey State Machine**: Supports both **hold-to-dictate** (release inserts immediately) and **tap-to-toggle** hands-free dictation on a configurable global hotkey.
- **Universal STT Backend**: Uses the user's configured OpenAI-compatible `/v1/audio/transcriptions` endpoint (cloud Whisper/Deepgram/Groq or local `whisper.cpp`/faster-whisper) with optional LLM cleanup pass (punctuation, filler removal, context-aware formatting for email vs code vs chat based on foreground app).
- **Inserted-Text Memory & Correction Learning**:
  - After injecting text (via Win32 `SendInput` / clipboard-preserve paste), Auther records the inserted span and monitors subsequent UIA text changes in that control for a short window (`InsertedTextMemory`).
  - When the user manually fixes a misheard word or proper noun, `DictationCorrectionDetector` extracts the `(misheard → corrected)` pair and saves it to `DictationVocabulary` (SQLite), automatically biasing future transcriptions and cleanup prompts.
- **Searchable Transcript Archive**: Local SQLite history of every dictation with one-click re-copy/re-insert.

### Pillar 5: OneBrain + Autonomous Agents, Work Shelf, Open MCP & Chrome Bridge (`Auther.Core` + `Auther.Agents`)
- **Universal Provider Router (Kept & Upgraded)**:
  - Unlimited named profiles (OpenAI, Anthropic-compatible, Gemini, Ollama, LM Studio, llama.cpp, OpenRouter, custom base URL).
  - Auto-discovery of local servers (`localhost:11434`, `1234`, `8080`, `3000`).
  - Streaming SSE tool calls + `<tool_call>` fallback for small local models, plus **request prewarming** and **automatic context compaction** (`BrainCompactionPolicy`).
- **OneBrain Unified Context**:
  - Voice companion turns, live guided walkthroughs (`guide_task` / `report_guide_step`), and background agent job reports all share a single **Standing Context Ledger** and local user memory (`SQLite` + Markdown), so asking *"what did that research job find?"* works seamlessly by voice.
- **Background Jobs & Persistent Work Shelf (`Auther.Agents`)**:
  - Every spawned job gets a dedicated folder under `%LOCALAPPDATA%\Auther\Jobs\<job-id>\` containing `report.md`, `.auther/memory.md` (re-injected after compaction/resume), `tmp/`, and `output/` (deliverables only).
  - Live `update_plan` progress streams directly to the Arc Notch and Work Shelf ink cards, ending with a structured reply + verifiable citations (`StructuredFinalReply`).
  - **Scheduled Routines**: Recurring schedules (interval / daily / weekly) with `RoutineWakeGate` so missed runs handle sleep/wake gracefully.
- **Surpassing HeyClicky — Open MCP Client**:
  - Built-in **Model Context Protocol (MCP)** client supporting `stdio` local servers and `Streamable HTTP / SSE` remote servers with loopback OAuth discovery (`McpOAuth`, `LoopbackCallbackServer`).
  - Users can plug in *any* MCP server (GitHub, Linear, Gmail, Notion, local filesystem, databases, custom scripts) without being locked into a proprietary SaaS proxy.
- **Voice Transport & TTS Architecture** `[Engineering Call]`:
  - **Universal Turn-Based Streaming Pipeline (Default for all BYOK & local models)**: WASAPI mic + VAD → OpenAI-compatible `/v1/audio/transcriptions` (or local `whisper.cpp`/faster-whisper) → streaming LLM router → sentence-chunked TTS supporting **Windows built-in `SpeechSynthesizer`** (zero-config offline default) and **OpenAI-compatible `/v1/audio/speech`** (cloud or local Kokoro/Piper HTTP server).
  - **Optional Native Realtime Adapter**: Pluggable WebSocket PCM bidirectional transport (`OpenAI Realtime` / `Gemini Live`) activated automatically when a profile opts into realtime speech-to-speech, sharing the exact same OneBrain tool dispatcher.
- **Built-in Native Tools vs. Open MCP** `[Engineering Call]`:
  - Reimplement all **OS-native & desktop primitives** in C#: `draw_on_screen`, `manage_notepad`, `open_or_focus_app`, `click_ui_element`, `type_text_or_hotkey`, `switch_screen_or_window`, `drag_and_drop`, `create_windows_shortcut`, `create_files_or_code`, `google_search`, `guide_task`, `report_guide_step`, `show_3d_explainer`, and `spawn_agent`.
  - **Retire hardcoded third-party SaaS integrations** (such as legacy `gmail_action`) in favor of the **open MCP client** and **Chrome Bridge** so Auther stays clean and supports any service without maintaining bespoke OAuth REST clients.
- **Signed-In Chrome Bridge** `[Engineering Call]`:
  - Uses **Native Messaging Host (`Auther.BrowserHost.exe`) + Manifest V3 Chrome Extension (`browser-extension/`)** with a pinned manifest key and automatic HKCU native-messaging registry registration on setup (bypassing Chrome 136+'s `--remote-debugging-port` default-profile restriction). Operates in a dedicated task tab group with ref-based DOM snapshots, batched actions, and proof screenshots saved to `output/`.
- **Safety Modes (Kept & Enforced Everywhere)** `[Engineering Call]`:
  - `voice_auto`: Immediate execution with visual pointer/stroke feedback; approval toast before overwriting files, deleting/archiving data, or sending external messages.
  - `confirm_every`: Explicit approval toast (with editable draft preview in an Ink Note) before every OS click, app launch, file write, MCP write tool, or browser submit.
  - `tutor_only`: Vision, voice, animated drawing, 3D explainers, Ink Notes, and `guide_task` remain active; all OS/file/external mutations are cleanly blocked with explanation.
  - **Unannotated MCP Tools**: Any third-party MCP tool missing `readOnlyHint: true` defaults to **mutating/gated** (safe by default), with per-server and per-tool allowlists persisted in SQLite.
  - **Unattended Background Jobs & Routines**: When a background job or scheduled routine hits an approval-gated action, it **pauses durably** (persisting pending tool-call state to SQLite) and surfaces an **Approval Card** on the Work Shelf + Arc Notch badge until the user approves, edits, or cancels it—surviving app restarts cleanly.

---

## 7. Phased Delivery Roadmap

Each milestone produces a **compiling, tested, runnable** application:

1. **Milestone 1 — Clean Foundation & Native Shell**:
   - Archive legacy app to `legacy/`, scaffold `Auther.sln` (7 projects + `Auther.Tests`), implement `Auther.Contracts` (0–1000 math, tool schemas, safety modes), `Auther.Platform` (Win32 hotkeys, Credential Manager, UIA + snapping, DXGI capture, `NonRudeWindow`), and `Auther.App` (WinUI 3 Arc Notch + Ink & Paper + Gel UI kit + Settings with Universal Provider Router & local server discovery).
2. **Milestone 2 — OneBrain Voice Companion & Self-Learning Dictation**:
   - `Auther.Core` universal streaming LLM router (OpenAI/Ollama/LM Studio/Gemini), WASAPI mic + VAD + TTS/STT, `DictationController` (tap/hold state machine, inserted-text correction detector, vocabulary & archive in SQLite), and `guide_task` live walkthrough loop.
3. **Milestone 3 — Animated Pen-Stroke Overlay & Scroll-Following**:
   - `Auther.Drawing` Direct2D/DirectComposition click-through overlay, spring-animated pen strokes with nib pose, procedural drawing sound foley, synced live captions, `IScreenScrollFollower`, pinned Ink Notes / Edge-Stack cards, and MP4 lesson recorder.
4. **Milestone 4 — DaVinci Studio 3D Engine**:
   - `Auther.Drawing3D` Vortice Direct3D11 renderer, HLSL ink-and-seam + studio ground/shadow shaders, GPU picking, exploded-view controls, 3D-anchored glowing labels, procedural presets + dynamic AI-generated JSON 3D scene loader.
5. **Milestone 5 — Autonomous Background Agents, Work Shelf, Open MCP & Chrome Bridge**:
   - `Auther.Agents` job workspaces (`report.md`, `.auther/memory.md`, `output/`), Work Shelf UI, scheduled routines, open MCP client (`stdio` + HTTP/SSE + OAuth loopback), and `Auther.BrowserHost` Chrome tab-group bridge wired into OneBrain.

---

## 8. Left to the Builder

The following implementation details are intentionally left to the engineering plan and builder:
- Exact NuGet minor versions compatible with `.NET 10` (`net10.0-windows10.0.22621.0`) and WinAppSDK 1.6/1.7+.
- Exact SQLite schema column types/indices for vocabulary, transcript archive, and job history.
- Internal animation spring constants, paper-grain procedural noise parameters, and audio synthesis waveforms.
- Specific unit test fixtures and mock implementations for Win32/DXGI/WASAPI interfaces in `Auther.Tests`.
