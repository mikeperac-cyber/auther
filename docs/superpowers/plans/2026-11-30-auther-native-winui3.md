# Auther Native WinUI 3 + Direct3D11 Implementation Plan

> **For agentic workers:** Executing inline straight through all 5 milestones per explicit user instruction ("continue to the end of all milestones, don't ask me anything").

**Goal:** Build a native `.NET 10` + WinUI 3 + Vortice Direct2D/Direct3D11 Windows desktop AI companion (`Auther.sln`) matching and surpassing HeyClicky v1.1.7 across all 5 pillars.

**Architecture:** Clean 9-project `.NET 10` solution (`Auther.Contracts`, `Auther.Platform`, `Auther.Drawing`, `Auther.Drawing3D`, `Auther.Core`, `Auther.Agents`, `Auther.BrowserHost`, `Auther.App`, `Auther.Tests`) plus a Manifest V3 Chrome extension (`browser-extension/`), with the legacy Tauri/React app archived under `legacy/`.

**Tech Stack:** `.NET 10` (`net10.0-windows10.0.22621.0`), `Microsoft.WindowsAppSDK`, `Vortice.Direct3D11`, `Vortice.Direct2D1`, `Vortice.DXGI`, `Vortice.D3DCompiler`, `Vortice.DirectWrite`, `NAudio`, `Microsoft.Data.Sqlite`, `System.Text.Json`, `xUnit`.

**Spec:** [2026-11-30-auther-native-winui3-design.md](file:///c:/Users/MIKE/Documents/auther-main/docs/superpowers/specs/2026-11-30-auther-native-winui3-design.md)

## Global Constraints
- Target `net10.0-windows10.0.22621.0`, `x64`, unpackaged WinUI 3 (`WindowsPackageType=None`).
- Zero paywall, zero telemetry lock-in, zero plaintext secrets (Windows Credential Manager only).
- Strict `0–1000` normalized coordinates clamped to `[0, 1000]` with 40-unit UIA control snapping.
- Three safety modes (`voice_auto`, `confirm_every`, `tutor_only`) enforced across OS, file, MCP, and browser tools.
- No single source file > 800 lines; every milestone must pass `dotnet build` and `dotnet test`.

## Review Focus
- Out-of-bounds or NaN coordinates in `0–1000` conversion → clamped safely to `[0, 1000]` without exceptions.
- Unannotated MCP tools (missing `readOnlyHint: true`) → treated as mutating/gated by default unless allowlisted.
- Unattended background job hitting an approval-gated tool → pauses durably in SQLite and resumes cleanly on approval.
- Malformed or partial SSE / `<tool_call>` chunks from local LLMs → parsed resiliently without crashing stream.
- Dictation correction detection when user deletes or edits unrelated text → ignores non-matching edits and only learns high-confidence single-token/phrase corrections.

---

### Milestone 1: Archive Legacy, Scaffold `Auther.sln`, Contracts, Platform & WinUI 3 Shell
- Move legacy Tauri/React files into `legacy/` (preserving `docs/`, `.git/`, `AGENTS.md`, `ARCHITECTURE.md`).
- Create `Auther.sln` and all 9 `.csproj` files (`Auther.Contracts`, `Auther.Platform`, `Auther.Drawing`, `Auther.Drawing3D`, `Auther.Core`, `Auther.Agents`, `Auther.BrowserHost`, `Auther.App`, `Auther.Tests`).
- Implement `Auther.Contracts`: `NormalizedPoint`, `NormalizedRect`, `DisplayInfo`, `CoordinateMath`, `SafetyMode`, `ProviderProfile`, `AudioConfig`, `DrawElement`, `ToolCallRequest`, `ToolExecutionResult`, `CanonicalTools`, `IScreenCaptureService`, `IUiaService`, `ISecretStore`, `IScreenScrollFollower`, `IAudioService`, `IOverlayCanvas`.
- Implement `Auther.Platform`: `WindowsCredentialStore` (`advapi32`), `Win32WindowHelper` (`WS_EX_NOACTIVATE`, `WS_EX_LAYERED`, `WS_EX_TRANSPARENT`, `WDA_EXCLUDEFROMCAPTURE`, `FullscreenGuard`), `GlobalHotkeyService`, `WindowsUiaService` + 40-unit `UiaSnapper`, `Win32InputService` (`SendInput`, `ShellExecuteW`), `DxgiScreenCaptureService`, `WindowsScrollFollower`, `WasapiAudioService` (mic capture + VAD + procedural foley mixer + SAPI/WinRT TTS).
- Implement `Auther.App`: WinUI 3 unpackaged host (`App.xaml`, `ArcNotchWindow`, `InkPaperTheme` / `WobblyCard` / `GelButton`, `SettingsWindow` with Universal Provider Router & local server discovery, `FloatingInkNoteWindow`, `WorkShelfWindow`, `ActionApprovalWindow`, `Studio3DWindow`).
- Verify `dotnet build` & `dotnet test` (coordinate clamping, UIA snapping, safety policy tests).

### Milestone 2: OneBrain Voice Companion, Universal LLM Router & Self-Learning Dictation
- Implement `Auther.Core`:
  - `UniversalLlmRouter`: OpenAI-compatible SSE streaming, native `tool_calls` + `<tool_call>` fallback parser, local server discovery (`11434`, `1234`, `8080`, `3000`), request prewarming, `BrainCompactionPolicy`.
  - `OneBrainSession`: Unified voice + chat + tool-execution + `guide_task` / `report_guide_step` + `StandingContextLedger` backed by SQLite (`AutherDatabase`).
  - `RealtimeVoiceAdapter`: Optional OpenAI Realtime / Gemini Live WebSocket PCM transport sharing OneBrain tool dispatcher.
  - `DictationController`: Tap-vs-hold hotkey state machine, `/v1/audio/transcriptions` STT + LLM cleanup pass, `InsertedTextMemory`, `DictationCorrectionDetector`, `DictationVocabulary` + `DictationTranscriptArchive` in SQLite.
  - `DesktopToolExecutor`: Native execution of all OS/file/window/shortcut/search/notepad/3D/agent tools governed by `SafetyPolicyEngine`.
- Verify with xUnit tests for SSE + `<tool_call>` parsing, dictation state machine & correction learning, safety mode enforcement, and compaction policy.

### Milestone 3: Direct2D/DirectComposition Pen-Stroke Overlay, Scroll-Following & MP4 Recorder
- Implement `Auther.Drawing`:
  - `ScreenDrawingOverlay`: Click-through Win32 + Direct2D1/DirectWrite transparent overlay with per-rect dynamic hit-testing.
  - `PenStrokeAnimator` & `ScreenPenMath`: Spring-driven animated strokes (`pointer`, `box`, `arrow`, `circle`, `freehand_path`, `highlight`) with moving nib pose, organic ink wobble, and synced `LiveCaption` timeline.
  - `DrawingFoleySynthesizer`: Procedural felt-tip/paper-scratch PCM sound foley via NAudio.
  - `ScrollFollowController`: Subscribes to `IScreenScrollFollower` and smoothly translates active marks, fading off-screen marks cleanly.
  - `LessonPlaybackEngine` & `Mp4LessonRecorder`: `LessonPlaybackScript` timeline + Media Foundation MP4 writer compositing desktop capture + overlay + audio.
- Verify with xUnit tests for stroke math, spring progression, scroll-follow translation/fade, and lesson timeline sequencing.

### Milestone 4: Vortice Direct3D11 DaVinci Studio 3D Engine
- Implement `Auther.Drawing3D`:
  - HLSL shaders (`Shaders/davinci_ink_and_seam.hlsl`, `Shaders/studio_ground.hlsl`, `Shaders/davinci_picking.hlsl`) compiled via `Vortice.D3DCompiler`.
  - `MeshBuilder`, `CatmullRomCurve`, `EarClipping`, `Scene3D`, `Node3D`, `LabelPlacement3D` (3D→2D projection with collision avoidance).
  - `DaVinciStudioRenderer`: Vortice D3D11 renderer targeting `SwapChainPanel` with ink-and-seam outlines, studio ground contact shadows, GPU ID-buffer picking, and smooth exploded-view interpolation.
  - `DynamicSceneLoader`: Built-in procedural presets (engine, neural network, GPU pipeline, solar system) + declarative JSON 3D scene graph parser for AI-generated `show_3d_explainer` scenes.
- Verify with xUnit tests for geometry builders, Catmull-Rom curve flattening, ear-clipping triangulation, JSON 3D scene parsing, and 3D→2D label collision avoidance.

### Milestone 5: Autonomous Background Agents, Work Shelf, Open MCP Client & Chrome Bridge
- Implement `Auther.Agents`:
  - `JobWorkspaceManager`: Creates `%LOCALAPPDATA%\Auther\Jobs\<job-id>\` (`report.md`, `.auther/memory.md`, `tmp/`, `output/`).
  - `AutonomousJobRunner`: Multi-step tool loop with live `update_plan` progress, durable SQLite suspension when hitting an approval-gated tool (survives restart), and `StructuredFinalReply` with verifiable citations fed back into OneBrain.
  - `RoutineScheduler`: Interval/daily/weekly recurring schedules with `RoutineWakeGate` sleep/wake handling.
- Implement Open MCP Client (`Auther.Core.Mcp`):
  - `McpClientManager`, `StdioMcpTransport`, `HttpSseMcpTransport`, `McpOAuthLoopback` (PKCE + local callback server), `McpToolCatalog`, and SQLite per-server/per-tool trust allowlists (unannotated tools default to mutating/gated).
- Implement Signed-In Chrome Bridge:
  - `Auther.BrowserHost`: Native Messaging Host (`stdin`/`stdout` length-prefixed JSON ↔ loopback WebSocket/HTTP to `Auther.Core.Browser.BrowserBridgeServer`) + HKCU registry installer.
  - `browser-extension/`: Manifest V3 extension (`manifest.json`, `background.js`, `content.js`) with task tab groups, ref-based DOM snapshots, batched actions, and proof screenshots.
- Wire everything cleanly into `Auther.App` (Arc Notch, Work Shelf, Approval Queue, 3D Studio Card, Ink Notes, Settings) and run full `dotnet build` + `dotnet test`.
