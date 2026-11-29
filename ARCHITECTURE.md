# ARCHITECTURE.md — AetherCursor System Architecture

## 1. Dual-Target Runtime Architecture

AetherCursor is engineered with a clean separation between its **React/TypeScript Overlay & Studio UI** (`src/`) and its **Platform Runtime Layer**, allowing identical tool execution and AI orchestration across:
1. **Native Windows Desktop (`src-tauri/`)**: Tauri v2 + pure Rust backend using Win32 APIs (`WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW`, 30Hz dynamic cursor hit-testing, `SendInput`, `ShellExecuteW`, `uiautomation`, `keyring` Credential Manager, `cpal` VAD, Windows SAPI / WinRT Speech).
2. **Live Browser Preview (`server.ts` + Simulated Desktop Workspace)**: Express server serving Vite and proxying `/api/llm/*`, `/api/audio/*`, `/api/web/search`, and `/api/workspace/*` alongside an interactive multi-window simulated desktop canvas so all 9 tools, precision cursor physics, SVG annotations, floating notepads, and OpenAI-compatible local/cloud models can be tested end-to-end in the browser.

```text
┌───────────────────────────────────────────────────────────────────────────┐
│                         AetherCursor Frontend (src/)                      │
│  AICursor · AnnotationLayer · FloatingNotepad · VoicePill · SettingsModal │
│         coordinates.ts (0–1000) · toolDispatcher.ts · audioEngine.ts      │
└──────────────────────────────┬────────────────────────────────────────────┘
                               │ runtimeBridge.ts
              ┌────────────────┴────────────────┐
              ▼                                 ▼
┌───────────────────────────┐     ┌─────────────────────────────────────────┐
│  Tauri v2 Native IPC      │     │  Browser Preview Runtime (server.ts)    │
│  - overlay.rs (30Hz hit)  │     │  - /api/llm/probe (Ollama/LM/Bionic)    │
│  - capture.rs + uia.rs    │     │  - /api/llm/models & /api/llm/chat SSE  │
│  - os_control.rs (Win32)  │     │  - /api/audio/transcriptions & speech   │
│  - llm_router.rs + keyring│     │  - /api/web/search & /api/workspace     │
│  - audio.rs + coder_tools │     │  - DesktopWorkspace simulated UIA apps  │
└───────────────────────────┘     └─────────────────────────────────────────┘
```

## 2. Universal OpenAI-Compatible Provider Router

- **Profiles**: Unlimited named profiles (`Custom OpenAI-Compatible`, `Ollama`, `LM Studio`, `Bionic`, `llama.cpp`) with Base URL, optional API key (stored in Windows Credential Manager via `keyring` on native, or session/server config in preview), custom headers, and selected model ID.
- **Auto-Discovery**: Startup and manual probing against:
  - LM Studio: `http://localhost:1234/v1/models`
  - Ollama: `http://localhost:11434/v1/models`
  - Bionic / llama.cpp: `http://localhost:8080/v1/models` and `http://localhost:3000/v1/models`
- **Adaptive Tool Parsing**:
  - When `supportsNativeTools` is enabled, sends OpenAI `tools` definitions and parses `choices[0].delta.tool_calls`.
  - When disabled or `compactPromptMode` is active (for `<10B` local models), injects compact tool specs into the system prompt and extracts `<tool_call>{"name":...,"arguments":...}</tool_call>` blocks incrementally from the text stream.
- **Smart Context Compression**:
  - Scales captured screen frames to `768px`, `1280px`, or `1568px` max edge at JPEG quality 75.
  - Filters UIA elements to the top 40 interactive controls closest to the active window/cursor.

## 3. Visual Layer & Hit-Testing Contract

- **Overlay**: Transparent always-on-top canvas. On Windows, `overlay.rs` runs a 30Hz background cursor tracker that removes `WS_EX_TRANSPARENT` only when the OS cursor intersects registered interactive DOM bounds (`FloatingNotepad`, `VoicePill`, `SettingsModal`, `ActionApprovalToast`).
- **Aesthetic Posture**: Dark obsidian glass HUD (`#0F172A` / `#1E293B`) for overlay controls and settings, paired with crisp light paper glass (`#FAFAF9` / `#FFFFFF`, `#0F172A` ink) for `FloatingNotepad` reading surfaces.
