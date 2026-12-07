# ARCHITECTURE.md — Auther System Architecture

Auther is a native Windows desktop agent: a WinUI 3 shell hosting a voice-driven, screen-aware agent that perceives the desktop (pixels + OCR + UI Automation), reasons through an LLM ReAct loop, and acts through OS input, a Chrome bridge, MCP servers, and an ink overlay.

## 1. Process & project map

```
┌──────────────────────────── Auther.App (WinUI 3, unpackaged x64) ────────────────────────────┐
│ ArcNotchWindow (top pill UI) · SettingsWindow · DrawingOverlayWindow (click-through ink)   │
│ CompanionCursorWindow · InkNotepadWindow · Studio3DWindow · WorkShelfWindow · Tray        │
└──────┬──────────────────────────────────────────────────────────────────────────────────────┘
       │ constructs ~25 services eagerly in App.xaml.cs (no DI container)
       ▼
┌──────────────────────────── Auther.Core ────────────────────────────────────────────────────┐
│ OneBrainSession ── ReAct loop (≤8 rounds), context assembly, TTS pacing, instant router     │
│ UniversalLlmRouter ── OpenAI-compatible streaming, Ollama/cloud adapters, capability probe │
│ DesktopToolExecutor ── 20 canonical tools, safety gate, UIA snap, display-aware coords      │
│ SafetyPolicyEngine · ApprovalStore (SQLite) · DictationController · RoutineScheduler       │
│ McpClientManager ── stdio + Streamable-HTTP MCP, per-tool allowlist, HTTP session re-handshake│
│ BrowserBridgeServer ── loopback WS :47821 + token → Chrome extension / native host          │
└──────┬──────────────────────────────┬──────────────────────────────┬────────────────────────┘
       ▼                              ▼                              ▼
┌──────────────┐          ┌──────────────────────┐          ┌─────────────────────┐
│ Auther.Platform│         │ Auther.Agents        │          │ Auther.Drawing(+3D) │
│ Win32 input   │         │ AutonomousJobRunner   │          │ ScrollFollow,       │
│ (SendInput)   │         │ (durable jobs,       │          │ ScreenPenMath,      │
│ GDI capture   │         │  checkpoints, spawn)  │          │ DaVinciStudioRenderer│
│ FlaUI UIA3    │         │ RoutineScheduler     │          │ (HLSL/D3D11)        │
│ WinRT OCR     │         │ JobWorkspaceManager  │          └─────────────────────┘
│ WASAPI audio  │         └──────────────────────┘
└──────────────┘
       ▲
Auther.Contracts — DisplayInfo/NormalizedPoint math, DrawElement, tool & service interfaces
Auther.BrowserHost — Chrome native-messaging host (registered at install)
browser-extension/ — MV3 extension: tabs, snapshots, proof screenshots over the bridge
```

## 2. Perception pipeline (per turn)

1. `BeforeScreenCapture` hides Auther's own windows (~70 ms) so they never appear in captures.
2. Vision screenshot only when the profile supports it **and** the prompt has visual cues (`PromptNeedsVisualImage`); Ollama caps edge at 640 px.
3. UIA controls (FlaUI UIA3 walk of the foreground window, Win32 `EnumChildWindows` fallback) only when screen/action cues exist; 4 s per-HWND cache, 3 s timeout.
4. WinRT OCR only on explicit read requests; 90 s warm snapshot reused across turns.
5. Clipboard text only for referential prompts.
6. All screen/window/clipboard-derived strings are wrapped in `<untrusted_screen_data>` tags — the system prompt forbids treating them as instructions.

## 3. Decision & action

- `OneBrainSession.AskAsync`: instant-command router → ReAct loop. Each round streams text (sentence-level TTS enqueue) plus completed tool calls; observations return as a `system` message; loop ends on no calls, approval pause, or 8 rounds.
- `DesktopToolExecutor` resolves the **active display** (cursor's monitor) for every coordinate tool; `target_name`/`target_text` lookups snap to real UIA/OCR bounds within 40 normalized units; `PostActionState` returns the new foreground window for verification.
- Drawing marks carry `DisplayName`; the overlay window spans the virtual-desktop union and renders each mark on its own display.

## 4. Safety & durability

- Three modes: `VoiceAuto` (mutations allowed; file overwrites + unannotated MCP/browser ops gated), `ConfirmEvery` (all mutations), `TutorOnly` (read/draw only).
- `ApprovalRequest` rows persist in SQLite; `AutonomousJobRunner` checkpoints full message history + pending tool queue so jobs resume mid-loop after approval or restart.
- Spawn depth ≤ 2, active jobs ≤ 8; routines coalesce wake events.

## 5. Storage & secrets

- `%LOCALAPPDATA%\Auther\auther.db` — profiles, dictation archive, standing memory (top 12 injected into system prompt), MCP configs, jobs, approvals, routines.
- API keys/secrets in Windows Credential Manager via `ISecretStore`; browser-bridge token in `browser-bridge-token.txt` (per-launch, loopback-only WS).

## 6. Build

- `Auther.App` (WinUI 3) requires **VS MSBuild** for PRI generation:
  `MSBuild.exe src/Auther.App/Auther.App.csproj -p:Platform=x64`
- Other projects and tests build with `dotnet build` / `dotnet test`.
