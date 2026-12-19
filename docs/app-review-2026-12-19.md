# Auther — how it looks, works, and connects

**Review date:** 2026-12-19 · **App:** Auther 2.0.0 (Native) · **Mode:** read-only investigation + live run (no source changes)

---

## Method and live conditions

- Read the solution (~19.4k lines C#/XAML across 9 projects), with three parallel read-only traces: Core pipeline, App/UI shell, Platform/Agents/Drawing/Browser.
- Launched the current `src/Auther.App/bin/x64/Debug/.../Auther.App.exe` build (binary 12/16 14:38, newer than the latest source edit at 14:37) and drove it through UI Automation (notch, expanded sheet, all Settings sections, Work Shelf, Ink Notepad).
- Ran the existing x64 Debug test suite: **170 passed / 0 failed / 0 skipped** in 1 s with `AUTHER_SKIP_LIVE_AUDIO=1`.
- **Ollama was not running** (`127.0.0.1:11434` refused connections; LM Studio 1234 closed). The active saved profile is `Ollama · qwen2.5vl:7b`, so no live model answer was produced. The UI, offline local commands, settings and windows still worked.
- One crash occurred during the live pass (see **P0**). The app was relaunched afterwards (PID 23284) and left running.

### Screenshots captured from the live app (`.zwork/app-review/`)

| File | What it shows |
|---|---|
| `pill-idle.png` | Collapsed Dynamic Island pill (376×54) |
| `sheet.png` | Expanded Studio sheet (560×426) |
| `settings-models.png` | Settings → Models & Keys (900×640) |
| `work-shelf-empty.png` | Work Shelf with zero jobs / approvals / routines |
| `notepad.png` | Ink Notepad with the welcome note and paper swatches |

CUA screenshots were unavailable to this model, so these are window-local GDI captures made only for the Auther window I launched. They are ignored by git (`.zwork/`).

---

## 1. What Auther is

A native **WinUI 3 / .NET 10** Windows desktop "screen-aware companion": a top-center dynamic-island pill that can read the screen aloud with a spotlight, chat (typed or voice), draw guidance on screen, write in an Ink Notepad, show 3D explainers, run background agents, and call MCP/browser integrations. The retired Tauri+React app in `legacy/` is unrelated.

### Visual language

The design system is a deliberate collage of three moods, declared in `src/Auther.App/Themes/InkPaperTheme.xaml`:

- **"Machined dark studio"** — background `#141417`, sidebar `#111114`, card `#1C1C21`, border `#2A2A32`, primary text `#F5F5F7`, muted `#8A8A94`.
- **Specular liquid glass** — the pill uses a vertical gradient `#F61C1D24 → #F6101116` with a 1 px white-alpha "specular rim" and 19 px radius; the expanded card is 534 px wide, radius 22, with a dot-grid canvas (`DotGridHelper`).
- **Ice-blue gel CTA** — gradient `#FFFFFF → #DCE9FF → #A7C8FF → #89B3FF` with dark `#0C1324` text; used for the talk button, "Save & Activate", "Launch Agent" and the "Open · Unlimited" badge.
- **Pastel icon tiles** — blue `#D7E5FF`, butter, sage `#D3F0DC`, peach, lavender, rose, used in the Settings sidebar and header tile.
- **Warm ink & paper** — the Ink Notepad / Board / 3D canvas are the light counterpart: paper `#FBF7EC`, wash `#F4EEE2`, ink `#2B2620`, seven paper stocks (parchment, sky, butter, sage, lavender, peach, rose).
- **Type** — Segoe UI Variable Display for titles (12.5–22 px), Segoe UI Variable Text for body (12–14.5 px), Segoe UI Variable Small for pills, Segoe Print for drawn callouts, Ink Free for the notepad handwriting toggle. Small muted labels (10.5–11.5 px) are common.
- Every window root hard-codes `RequestedTheme` Dark or Light and many literal hex colours, so system light/high-contrast themes are not honoured.

### Surfaces (as built)

| Window | Size (DIP) | Role / look |
|---|---|---|
| **ArcNotchWindow** | 376×54 collapsed; 560×426 expanded; 560×492 when an approval is pending | The main shell: top-center pill with the red gradient pointer mark, "Auther" status, a 5-bar blue waveform/phase dot, and 7 icon buttons (Read Screen, Talk, Voice replies, Notepad, Work Shelf, Settings, Chevron). Expanded = a 534 px dot-grid glass sheet. |
| **SettingsWindow** | 900×640 | Two-pane dark studio: 48 px top bar, 228 px sidebar with pastel icon tiles, dotted content column (max 560). 10 sections: Models & Keys, General, Language, Voice, Microphone, Dictation, Shortcuts, Cursor, Integrations & MCP, Agents & Safety. Footer "Auther 2.0.0 (Native)", badge "Open · Unlimited". |
| **WorkShelfWindow** | 820×650 | Dark studio dashboard: header with job count, "Start a Background Job" card with three recipe chips, "Ready to start" templates, Pending Approvals ("NEEDS YOU"), Scheduled Autonomous Routines, Background Workpieces & Deliverables. Empty states are written out ("All caught up", "No recurring routines yet", "No background jobs yet"). |
| **InkNotepadWindow** | 480×540, top-right, always-on-top | Warm paper note with tag/title/status, 7 colour swatches, editable editor (Ink Free / Segoe UI Variable Text), word-count footer, `Aa` handwriting toggle, `▶ Read`, `Scan Screen`, `Pinned`, `Copy`, `Save .md`. Live: opened with a 47-word welcome note. |
| **Studio3DWindow** | 920×620 | "DaVinci 3D Studio": dark header with 4 preset pills (Engine, Transformer, GPU, Orbits), warm-paper canvas with the model, a "Parts & Callouts" card (list + description), and Explode/Orbit sliders. **The 3D is painted as XAML polygons on a Canvas — no D3D pipeline remains** (`Studio3DWindow.xaml.cs:82-138`). |
| **CompanionCursorWindow** | 248×50 transparent | Click-through always-on-top cursor: red glossy arrow in a radial glow, two velocity "ghost" arrows, optional glass action badge ("Acting…"). |
| **DrawingOverlayWindow** | union of all display bounds | Click-through always-on-top annotation layer: pen marks, spotlight highlight, live captions; hidden until marks exist. |
| **BoardWindow** | 720×480 | Light grid-paper drawing board, opened by `draw_on_screen` with `surface: board`; optional caption footer. |
| **FollowupChipsWindow** | 640×52 | Floating dark glass suggestion chips anchored below screen marks; falls back to inline chips in the notch when there is no anchor. |

### Notch interaction model (live + code)

- Click the wordmark or chevron (or re-launch the app → single-instance wake) to expand. **No hover-to-expand.** The expanded card collapses on a 6 s timer (hover re-arms it, max 20 s); the timer does not check whether the user is typing in the prompt. After 30 s collapsed+idle the window hides entirely.
- Expanded live top bar: `Ava · Edge` green voice chip → `Seeing: <foreground app>` → `Ollama · qwen2.5vl:7b` → `Voice Auto` safety chip. Then the welcome bubble, quick chips `✦ Read my screen`, `✦ Screen to Note`, `✦ 3D Engine`, the ice-blue `Alt + Space to talk` button, a prompt field ("Ask Auther or type 'find …'") and the `Run as Background Agent` icon.
- After a reply: `⧉ Copy`, `♪ Read aloud`, `✎ Save to note`, and up to 4 follow-up chips; approval requests replace the middle with an amber `Approve <tool>?` card (Approve / Cancel).
- Phases drive the pill: Idle, Thinking, Speaking, Listening, Dictating, Drawing, AgentWorking, ApprovalWaiting, Guiding. Waveform only for Speaking/Listening/Dictating.
- One-click icons: Read Screen Aloud (expand + OCR + TTS + line spotlight), Talk (start/stop voice capture), Voice replies toggle, Notepad, Work Shelf, Settings, safety-mode cycle chip.

---

## 2. How it works

### Project map

| Project | Role |
|---|---|
| `Auther.Contracts` | DTOs, enums, `CanonicalTools` (22), `VoiceCatalog`, geometry (`DisplayInfo`, normalized 0–1000 per display), service interfaces |
| `Auther.Platform` | GDI `CopyFromScreen` capture (class named `DxgiScreenCaptureService`), WinRT OCR, FlaUI UIA3, Win32 SendInput, NAudio capture/playback (named `WasapiAudioService`), Whisper.net STT, Kokoro ONNX TTS, Edge/ElevenLabs/OpenAI TTS, Credential Manager, global hooks, tray |
| `Auther.Core` | `OneBrainSession` ReAct loop, `UniversalLlmRouter`, `DesktopToolExecutor` (22 tools), `SafetyPolicyEngine`/`SafetyPath`, `McpClientManager`, `IntegrationCatalog` (128 entries), `BrowserBridgeServer`, `DictationController`, `AutherDatabase` SQLite |
| `Auther.Agents` | `AutonomousJobRunner`, `RoutineScheduler`, `TaskSuggestionService`, `JobWorkspaceManager` |
| `Auther.Drawing` / `Auther.Drawing3D` | Overlay state + pen math/scroll-follow/foley; scene model, mesh builders, projection, label placement, CPU renderer (Vortice refs + HLSL files are dead) |
| `Auther.BrowserHost` | Chrome native-messaging host bridging the MV3 extension to the loopback WebSocket |
| `Auther.App` | WinUI 3 shell: every window above, the composition root, tray/hotkey wiring |
| `Auther.Tests` | 170 pure-logic/fake-service tests (no App, BrowserHost or JS tests) |

### Startup wiring — `src/Auther.App/App.xaml.cs:84-133`

There is **no DI container**. `App()` eagerly constructs ~24 services: `AutherDatabase`, `WindowsCredentialStore`, `DxgiScreenCaptureService`, `WindowsUiaService`, `WindowsScreenReaderService`, `Win32InputService`, `WindowsScrollFollower`, `WasapiAudioService`, `LocalWhisperSttService`, `DrawingFoleySynthesizer`, `ScreenDrawingOverlay`, `DaVinciStudioRenderer`, `UniversalLlmRouter`, `SafetyPolicyEngine`, `McpClientManager`, `BrowserBridgeServer`, `DesktopToolExecutor`, `OneBrainSession`, `DictationController`, `JobWorkspaceManager`, `AutonomousJobRunner`, `RoutineScheduler`, `TaskSuggestionService`, `GlobalHotkeyService`, `SystemTrayService`. It then loads preferences/audio config, sweeps interrupted jobs, and resolves the active provider profile.

`OnLaunched` (168-362): single-instance mutex + named wake/ack events → start BrowserBridge, ScrollFollower, Hotkeys, Tray → construct DrawingOverlay → CompanionCursor → ArcNotchWindow (show/activate) → wire cursor/notepad/board/follow-up/caption/tray/hotkey/approval events. Then background work: auto-discover local LLM servers (4 attempts, 15 s apart), warm up Kokoro TTS and Whisper STT, and a 20 s idle "screen warm" loop that captures/OCRs to keep a snapshot hot.

### One turn, end to end — `src/Auther.Core/OneBrain/OneBrainSession.cs`

1. **`AskAsync` (277-317)** serializes on a semaphore, sets `IsTurnActive`, appends the prompt to recent history, binds `TurnDisplay` to the cursor's monitor, and calls `AskAsyncCore`; `finally` compacts the enriched user message back to the raw prompt.
2. **Exact shortcuts (332-340)**: "read screen", "read my screen", "read aloud", "read to note", … → local OCR read-aloud with spotlight (no LLM).
3. **Instant local router (342-365, `TryMatchInstantCommand` 882-1003)**: clear/clear screen; "find/locate X"; "open X"; "search/google X"; "note/notepad …"; "draw/highlight …"; ≤6-word "3d" → `show_3d_explainer` preset; "click X"/"type X". Works offline. If the instant tool fails it falls through to the model.
4. **Context assembly (374-486)** (only when `includeScreenContext`): hides Auther's windows (`BeforeScreenCapture`), asks the router for capabilities, conditionally grabs a JPEG screenshot (vision-capable profiles; Ollama only on visual cues and max edge 640; cloud vision gets one every turn), gets the foreground window off-thread (2 s timeout), optionally enumerates 12/28 UIA interactive controls (3 s timeout, 4 s cache, only on visual/action cues), optionally OCR (only on explicit "read/what's written/…" cues, 90 s warm snapshot if same window). Everything screen-derived is wrapped in `<untrusted_screen_data>`. Clipboard text is added only for prompts containing this/that/paste/copied/clipboard/here.
5. **History**: system prompt (`You are Auther…` + top 12 standing memories) + enriched user message (image attached) + last 24 messages; images stripped from all but the most recent image message in compaction.
6. **ReAct loop (523-626), max 8 rounds**: `StreamChatAsync` → text deltas to the feed (`AssistantTextDelta`) and sentence-level TTS queue; complete tool calls collected. After the stream: assistant text saved to history; if no calls → break. Otherwise each call runs through `ExecuteToolSafelyAsync` (exceptions become failed tool results); observations are wrapped and appended as one `system` message; if any call is pending approval → break (voice path ends here). Tool activity updates the notch phase (Drawing / AgentWorking / Thinking).
7. **Stream error path (534-554)**: if an OCR snapshot exists and the question is about the screen, it falls back to an offline OCR digest; otherwise it returns `"Could not reach <profile> …"` and offers offline commands.
8. **After the loop**: teach-mode requests auto-append a lesson Markdown note if the model never wrote one; if nothing was spoken, `SpeakNaturallyAsync(fullReply)`; phase → Idle; return the combined text.
9. **Phase reset** only happens on those normal exits — a cancelled `AskAsyncCore` can leave the notch in Thinking/AgentWorking/Drawing.

### The 22 canonical tools — `Auther.Contracts/ToolsAndAgents.cs:149-172`, dispatch in `DesktopToolExecutor.cs:106-131`

- **Perception/read:** `read_screen_text` (OCR, optional query highlight), `scroll_screen` (notches, optional hover point), `system_wait` (50–10000 ms).
- **Desktop action:** `click_ui_element` (UI Automation name → unique match, else OCR whole-line, else x/y), `type_text_or_hotkey`, `drag_and_drop`, `open_or_focus_app`, `switch_screen_or_window` (focus window / move monitor / virtual desktop), `google_search`, `create_windows_shortcut` (writes a `.url` on Desktop or Start Menu), `create_files_or_code` (paths contained to the Jobs root).
- **Drawing/guidance/notes:** `draw_on_screen` (screen or board; pointers, boxes, circles, arrows, underline, highlight, text, numbers, Spotlight, Wash, FreehandPath, Clear; optional `steps` with spoken lines), `manage_notepad`, `guide_task`, `report_guide_step`, `show_3d_explainer`, `pin_cursor`, `suggest_followups`, `update_plan`.
- **Agent/integration:** `spawn_agent`, `mcp_call`, `browser_action`.

All handlers parse arguments via `TryParseArgs` (malformed/empty JSON → failed result, not an exception); coordinate tools use the active/turn display at normalized 0–1000 per display; mutation tools append a "Now foreground: process — title" `PostActionState`.

### Safety — `SafetyPolicyEngine.cs`, `SafetyPath.cs`

Three modes: **VoiceAuto** (default), **ConfirmEvery**, **TutorOnly**. Order of evaluation: read-only/overlay allowlist always allowed → TutorOnly blocks everything else → MCP/browser-specific gates → ConfirmEvery requires approval for the rest → VoiceAuto allows only its allowlist (fail-closed for new tools) → for `create_files_or_code`, approval if the project dir is outside the allowed Jobs root or a file would be overwritten.

- `ReadOnlyOrOverlayTools`: draw_on_screen, manage_notepad, guide_task, report_guide_step, update_plan, suggest_followups, pin_cursor, show_3d_explainer, read_screen_text, system_wait.
- `VoiceAutoTools`: click_ui_element, type_text_or_hotkey, drag_and_drop, open_or_focus_app, switch_screen_or_window, google_search, scroll_screen, spawn_agent, create_files_or_code, create_windows_shortcut.
- MCP: auto-allow only when cached `readOnlyHint && !destructiveHint`; otherwise allowlist in VoiceAuto, approval otherwise. Browser: `tabs/snapshot/extract/screenshot` read-only allowed unless ConfirmEvery; `open` only http(s) in VoiceAuto; everything else approval.
- Approvals persist as `ApprovalRequest` rows in SQLite (7-day TTL). `DesktopToolExecutor.ExecuteAsync` returns `PendingApproval` and raises `ApprovalRequested`; the notch shows the amber card. `AutonomousJobRunner.ResolveApprovalAsync` claims the row by row-count CAS, executes the approved tool with `preApproved:true`, and for jobs resumes from a checkpoint. **For a live voice turn (`JobId == null`) it executes the tool only — there is no resume of the model round, no observation back to the model, no answer.**
- Files: `SafetyPath.TryResolveContained` rejects rooted paths/`..` and resolves directory junctions/symlinks; `DesktopToolExecutor` re-checks the Jobs root regardless of policy. (Leaf symlink gap — see findings.)

### Storage — `AutherDatabase.cs`

%LOCALAPPDATA%\Auther\auther.db (SQLite, one fresh connection per call, no WAL/busy_timeout). Tables: `provider_profiles`, `standing_memory` (also holds `config:prefs`, `config:audio`, `config:active_profile`, `recent:prompts`, `suggestions:*`, `template:*`, `job:*`), `mcp_servers`, `mcp_tool_allowlist`, `agent_jobs` (json), `pending_approvals`, `agent_routines`, `dictation_archive`, `dictation_vocabulary`. Schema version 1 (`user_version`), no real migration steps. Secrets live in Windows Credential Manager as `Auther:<keyId>`; the browser token is `browser-bridge-token.txt`; jobs write under `%LOCALAPPDATA%\Auther\Jobs\<job-id>\` (`.auther/memory.md`, `tmp/`, `output/`, `report.md`).

Live DB snapshot during this review: 3 Ollama profiles, active `local-ollama` → `http://localhost:11434/v1`, model `qwen2.5vl:7b`; 0 jobs, 0 routines, 0 pending approvals, 0 MCP servers; preferences `ExcludeFromCapture=true`, `FullscreenGuard=true`, cursor `#FF3B30`; audio backend `EdgeNeural` with `en-US-AvaNeural` ("Ava · Edge" on the chip); `recent:prompts` = ["Can you look into my screen and…", "show 3d engine"].

### Background agents, routines, dictation, drawing

- **AutonomousJobRunner**: spawn depth ≤2, ≤8 active (Running/Queued/WaitingForApproval); up to 6 LLM/tool rounds; workspace + plan + memory; in-band LLM error → Failed; exceptions → terminal Failed/Cancelled; finalize writes `report.md` + `output/summary.md`, clears the checkpoint and injects a `job:<id>` memory. Approval pause stores full conversation state (`ConversationStateJson`) and resumes after approval/restart via `ResumeJobFromCheckpointAsync`. Startup sweep marks stale Running jobs Failed.
- **RoutineScheduler**: 15 s initial delay then a 30 s timer; due routines call `Jobs.StartJobAsync`; LastRun/NextRun advance only on success; missed intervals coalesce; daily/weekly intervals computed in local time. **TaskSuggestionService**: up to 3 JSON ideas from recent prompts, daily cache, 1 h failure backoff, single-flight, dismiss list.
- **Dictation**: global low-level keyboard hook; hold/tap Right-Ctrl (also Ctrl+Alt / Ctrl+Win PTT), Ctrl double-tap = text composer, Win double-tap = hands-free (VAD, 60 s cap). Records 16 kHz mono → Whisper local/cloud → vocabulary-learning → types text into the focused app → saves to `dictation_archive`; a 4 s later single-token correction becomes a learned vocabulary pair. Notch "Talk" button and Alt+Space capture voice into the prompt instead.
- **Drawing**: overlay state/animation lives in `Auther.Drawing`; pixels are rendered by `MarkRenderer` as XAML `Polyline`/`Border`/`TextBlock` on a canvas spanning the virtual desktop (single rasterization scale). Scroll-follow shifts marks on scroll (48 px/notch), fades at edges. Foley is synthesized in code (no sample).

---

## 3. How everything is connected

```
                   ┌──────────────────────── Auther.App (WinUI 3, unpackaged x64) ───────────────────────┐
  tray / global    │ ArcNotchWindow · SettingsWindow · WorkShelfWindow · InkNotepadWindow · Studio3DWindow  │
  hotkeys ────────▶│ DrawingOverlayWindow · CompanionCursorWindow · BoardWindow · FollowupChipsWindow        │
  second launch ──▶│ App.xaml.cs = composition root (no DI; ~24 services constructed eagerly)              │
                   └───────────────┬─────────────────────┬──────────────────────┬──────────────────────────┘
                                   │                     │                      │
                ┌──────────────────▼───────┐  ┌──────────▼──────────┐  ┌────────▼─────────────────────────┐
                │ OneBrainSession          │  │ UniversalLlmRouter  │  │ DesktopToolExecutor (22 tools)   │
                │ 8-round ReAct, context   │─▶│ OpenAI-compatible   │  │ safety gate, UIA snap, coords   │
                │ assembly, TTS pacing     │  │ SSE + Ollama native │  │ PostActionState verification    │
                └──────────────────────────┘  └─────────┬───────────┘  └────┬──────────┬──────────┬─────────┘
                     │ screen / audio / DB             │ Ollama :11434     │          │          │
                     ▼                                 ▼ + cloud APIs      ▼          ▼          ▼
          GDI capture · WinRT OCR · FlaUI UIA3   OpenAI, Gemini,    Win32 SendInput  MCP client  BrowserBridgeServer
          NAudio WaveIn/WaveOut · Whisper.net    OpenRouter, Groq,  UIA, overlay,     stdio /     ws://127.0.0.1:47821/bridge
          Kokoro ONNX · Edge/ElevenLabs TTS      LM Studio, Alibaba  notepad, board    HTTP        ▲  ?token (per launch)
          SQLite auther.db · Credential Mgr                         3D, files, jobs               │
                                                                                                   Auther.BrowserHost.exe
                                                                                                   ↕ Chrome native messaging
                                                                                                   MV3 extension (background.js)
```

- **Models:** `UniversalLlmRouter` special-cases Ollama (`Kind==Ollama` or URL contains `:11434`): native `/api/chat`, `keep_alive=6m`, `num_ctx=4096`, temperature 0.35, images/tools per capabilities from `/api/show`. Everything else is OpenAI-format `{BaseUrl}/chat/completions` SSE with optional `image_url` data URLs and streamed `tool_calls` (plus a `<tool_call>` text fallback). Capabilities for non-Ollama are whatever the profile claims (presets set tools+vision true for every model); the router self-heals once on 400/422 errors mentioning tool/image/vision by disabling the feature. Seven presets: Ollama Local, LM Studio, OpenAI, Gemini (`…/v1beta/openai`), OpenRouter, Groq, Alibaba SG. Auto-discovery probes 11434 `/api/tags`, 1234, 8080, 3000 `/models` at startup; if Ollama is found while a local profile is active it picks `qwen2.5vl:7b` when present, saves the profile, caches capabilities and warms it. API keys/half of custom header values come from Credential Manager (`provider:<id>`, `secret:<id>`).
- **MCP:** `McpClientManager` speaks JSON-RPC over stdio (persistent process per server, `Initialize` then tools/list with pagination) and Streamable HTTP POST (session id, SSE-or-JSON body, 45 s RPC timeout, one re-handshake on 404/401). Secrets: `mcp:<serverId>` Bearer. `IntegrationCatalog` has **128 entries** — 79 HTTP, 11 stdio, 20 browser, 18 native; only the 90 HTTP/stdio ones are MCP-capable. `ToMcpServerConfig` turns catalog entries into configs (default args `npx -y @modelcontextprotocol/server-<id>`, Docker override). Settings "Connect" saves + `RefreshToolsAsync` and paints "Connected". OAuth PKCE helpers exist but are unused. Only `mcp_call` reaches the model (server_id + tool_name + arguments JSON); cached tool schemas are used only for the safety allowlist.
- **Chrome bridge:** the MV3 extension (`browser-extension/manifest.json`, background.js) calls `chrome.runtime.connectNative("com.auther.browser_host")` → `Auther.BrowserHost.exe` (registered HKCU `NativeMessagingHosts`, allowed origin `chrome-extension://nleighncpbnlbmlmjdoapabfmanflbed/`) → length-prefixed stdio ↔ WebSocket `ws://127.0.0.1:47821/bridge/?token=<48 hex>` → `BrowserBridgeServer` → `browser_action` tool. Token is generated per launch (24 random bytes) and written to `%LOCALAPPDATA%\Auther\browser-bridge-token.txt`; every request is constant-time checked; one socket at a time, 25 s per request. Extension handles `tabs`, `open`, `snapshot`/`extract` (same), `screenshot`; everything else returns `Unsupported operation`.
- **OS integration:** `GlobalHotkeyService` (dedicated message-pump thread + `WH_KEYBOARD_LL`): Alt+Space wake, Ctrl+Alt/Right-Ctrl dictation, Ctrl double-tap text mode, Win double-tap hands-free, Ctrl+Win hold dictation, contextual Esc (cancel reading, stop speech, clear overlay). `SystemTrayService` creates its own message-only window and runtime-drawn tray icon: left click opens the sheet, right menu has open / read screen / new notepad / work shelf / voice studio / settings / quit. Single-instance mutex `Local\AutherDesktopSingleInstanceMutex` + named `WakeEvent`/`WakeAckEvent`: a second launch signals the running instance to open the sheet; an unresponsive "ghost" can be killed by the new instance. Fullscreen guard timer every 1 s hides the notch in exclusive fullscreen.
- **Build/install:** App requires VS MSBuild for WinUI PRI generation (`MSBuild.exe src/Auther.App/Auther.App.csproj -p:Platform=x64`); other projects/test build with `dotnet`. `scripts/install-auther.ps1` builds Release x64, runs tests, mirrors `%LOCALAPPDATA%\Auther\current`, registers the browser host, copies the extension, creates shortcuts, launches, smoke-tests, and prints status. Manual docs show the plain `dotnet` path for labs/tests.

---

## 4. Findings (prioritised)

### P0 — live crash when opening 3D Studio from the quick chip

- On the first run (PID 17268) I invoked the **`✦ 3D Engine`** quick chip on the expanded sheet. `AppendRecentPrompt("show 3d engine")` landed at 13:28:10; the process died at **13:28:11.197**.
- Windows Application log, Application Error **ID 1000**: faulting application `Auther.App.exe` 2.0.0.0 (Debug x64 path), **faulting module `CoreMessagingXP.dll` 10.0.26107.1009, exception code `0xc000027b`, fault offset `0x951d6`**. WER APPCRASH signature: `combase.dll` `800f1000` offset `0x3ca1a`; bucket `1592092279645747884`. Dump saved: `%LOCALAPPDATA%\CrashDumps\Auther.App.exe.17268.dmp` (19.5 MB). No `auther-crash.log` and no trace line were produced, so the managed `UnhandledException` handler never got it.
- Code path: `OnQuickChipClicked` (`ArcNotchWindow.xaml.cs:455-466`) → `SubmitAskAsync` → instant router `show 3d engine` (`OneBrainSession.cs:971-980`) → `show_3d_explainer` → `ExecuteShow3D` (`DesktopToolExecutor.cs:807-830`) → `Scene3DRequested` → notch handler (`ArcNotchWindow.xaml.cs:89-93`) → `OpenStudio3D` → `Studio3DWindow` ctor → `RefreshScene` → `RenderDaVinciViewport`.
- **Most recent uncommitted change in that file** (git diff) rewrote `RenderDaVinciViewport` from clear-and-rebuild to a pooled polygon/brush cache that mutates shared `PointCollection`s and adds/removes canvas children from `SizeChanged`. That is the prime suspect, not a proven root cause. Not reproduced (I did not intentionally crash the live session again), not root-caused. Next step: run under a debugger / inspect the dump, and first try reverting just the pooling diff or adding a try/catch around the window open for a diagnostic.
- Related: `DaVinciStudioRenderer.cs:5-8` states the GPU (Dirext3D11/HLSL/Vortice) pipeline was removed; the studio is CPU-painted XAML polygons.

### P1 — README/ARCHITECTURE drift (claims vs code)

1. **"Direct3D11 + HLSL 3D"** — no D3D calls remain; `Auther.Drawing3D` references Vortice and copies three HLSL files that nothing loads; `Studio3DWindow` paints sorted polygons on a WPF/WinUI Canvas.
2. **"DXGI capture"** is GDI+ `Graphics.CopyFromScreen`; **"WASAPI audio"** is NAudio `WaveInEvent`/`WaveOutEvent` (WinMM).
3. **"20 canonical tools"** — actually 22 (adds `scroll_screen`, `system_wait`).
4. **"128+ open MCP app integrations"** — 128 directory entries, 90 MCP-capable (79 HTTP + 11 stdio); 20 `BROWSER` and 18 `NATIVE` entries are shown but not MCP and `ToMcpServerConfig` throws. Many endpoints look unverified; stdio defaults guess `npx` packages (on Windows `npx.cmd` with `UseShellExecute=false` likely cannot start).
5. **"Screen context captured on demand per turn"** — after 8 s the app runs `WarmScreenContextAsync` every 20 s while idle (capture+OCR) to keep OCR warm; startup also downloads Whisper / Kokoro models when absent.
6. **Alt+Space conflict** — the wordmark tooltip says "Open Auther Studio Sheet (Alt+Space)", the expanded CTA says "Alt + Space to talk", and Settings → Shortcuts says "Wake & Ask Auther / Alt + Space". Actual binding: `WakeTriggered` → voice talk (`ArcNotchWindow.xaml.cs:106-111`).
7. Tests README says live OCR/WASAPI/Whisper tests skip when hardware/model is absent, but the OCR live test has no guard (it passed here); stale `tests/Auther.Tests/TestResults` sequence files record 156 tests, not the current 170.

### P1 — functional gaps

- **Voice approvals never resume the turn.** `OneBrainSession` breaks the loop on a pending approval; the notch Approve button calls `Jobs.ResolveApprovalAsync`, which for `pending.JobId == null` runs the approved tool once with `preApproved:true` and returns null. No observation goes back to the model, no follow-up round, no answer/spoken result. Only background jobs checkpoint and resume. Also every other call in the same round still executes after the first `PendingApproval`.
- **MCP tools never reach the model.** Only the generic `mcp_call` tool exists; the per-server `GetCachedTools()` list is consumed only by safety. After restart the cache is empty until the user visits Settings; `InvokeToolAsync` ignores `Enabled` and returns `Success=true` for JSON-RPC errors / `isError:true`.
- **Browser mutating operations are advertised but not implemented.** `browser_action`'s schema/prompt promises `click, type, submit, send, delete, dialog, evaluate, navigate`; `background.js` handles only `tabs`, `open`, `snapshot`/`extract`, `screenshot` and answers the rest `Unsupported operation`. Safety gating for those operations is moot.
- **Model profile save can create duplicates/orphan keys.** Id is re-slugged from Profile Name; the seeded default (`local-ollama`, name "Ollama (Local)") saved unchanged becomes `ollama-(local)` with a new secret id; old profiles are never listed/deleted and saved API keys are never indicated. Tests/probes/capabilities reset tools+vision to true for every preset.
- **`CompactMessages`** keeps every `system` message (tool observations) outside the 28k budget and moves them ahead of the non-system conversation when over budget — long tool sessions grow and answer context order is wrong.
- **`update_plan` is a fake success in voice** (only `AutonomousJobRunner` intercepts it). `create_files_or_code.open_in_vscode`, shortcut `arguments`/`hotkey`, pin-cursor min-hold mismatch are ignored schema fields.
- **Cancellation leaves the notch phase non-idle** (no try/finally reset in `AskAsyncCore`); `ReadScreenAloudAsync` skips the before/after capture hide, so it can OCR Auther's own windows.

### P1 — safety / privacy

- **`create_windows_shortcut` is in VoiceAutoTools and not checked against the Jobs root or overwrite rule** → VoiceAuto can write/overwrite `.url` files into Desktop or Start Menu\Programs from model-chosen arguments. Given screen/browser text is untrusted, this is the concrete prompt-injection gap parallel to the fixed `create_files_or_code` case.
- **`SafetyPath.TryResolveContained` leaves a symlinked file leaf**: it resolves directory reparse points while walking, but an existing file symlink inside the Jobs root that points outside passes and `File.WriteAllText` follows it. Directory junctions/symlinks are handled.
- **Mode asymmetries vs docs:** TutorOnly still allows manage_notepad writes, 3D, pins, etc. (they are in the read-only/overlay allowlist); ConfirmEvery allows MCP tools flagged `readOnlyHint && !destructiveHint` without confirmation; read-only browser ops are blocked in TutorOnly while those notepad writes are not. `preApproved:true` bypasses the whole engine.
- **Warm screen loop** captures and OCRs every 20 s while "idle" on the active display; combined with the model seeing screenshots, privacy messaging should say so.
- **Capture-yield omits BoardWindow and FollowupChipsWindow** (the aux handle list only includes Studio/WorkShelf/Settings via `GetAuxWindowHandles`), so those visible windows can appear in screenshots/OCR sent to the model. `BoardWindow` creation also replaces `_board` without closing a previous board.

### P2 — UX / reliability rough edges (selected)

- **Notch:** fixed expanded heights (426/492) can clip long approvals/feeds; auto-collapse timer can fire while typing; no hover expand; transparent root/pill margins intercept clicks intended for the app underneath; speaker toggle never updates its "ON" tooltip/AutomationProperties; safety chip changes fill text but not its XAML border.
- **Approvals UI:** a single `_pendingInlineApproval` field — a second pending request overwrites the first; resolving from Work Shelf doesn't clear the notch card, and the non-null pending field blocks auto-collapse (stuck-open island with stale approval).
- **Settings:** models/probes/test errors are swallowed or silent; no saved-profile list/delete; "Connect" in Integrations paints Connected immediately and ignores refresh failure; list count says "Showing 128 of 128 apps" while the code caps rendering at 60 with no "show more"; custom MCP command with args is stored as a single command string (likely fails); no headers/env/secret fields; no Chrome bridge status UI. Shortcuts page is a static three-row list missing Ctrl+Alt push-to-talk, Ctrl double-tap, Win double-tap. Cursor page doesn't reflect a saved non-red colour selection. Close buttons / colour swatches often lack accessible names; selection is colour-only; toggles/sliders often unlabeled.
- **Studio:** orbit drag doesn't update the Orbit slider (thumb goes stale; touching it jumps orientation); preset switch doesn't reset PartDetailText; labels are not keyboard-accessible.
- **Work Shelf:** raw enum label `Safety: VoiceAuto` vs "Voice Auto" elsewhere; only first 20 jobs shown; no loading/error state; no confirm/toast on add/delete routines/templates.
- **Notepad:** status can stay on "Scanning…" after a failed scan; read-aloud/scan errors swallowed. 480×540 always-on-top window; drag-region polling can start from its swatch buttons.
- **Layout/DPI:** Studio/WorkShelf/Settings use Resize only (not centred, no min sizes — narrow windows clip fixed rows); CompanionCursor size computed once from initial display (clips at screen edges/other DPI); overlay uses one raster scale for the union desktop; notch y offset is raw 8 px.
- **Robustness:** SQLite has no WAL/busy_timeout/transactions → concurrent writers can hit SQLITE_BUSY; `AppendRecentPrompt` is racy; schema v1 has no migrations. Hook install failure is silent with no rehook; tray ignores `Shell_NotifyIcon` failure and has no Explorer-restart re-add. Max-round job exhaustion still finalizes as Completed; active-job limit is a non-atomic count that counts WaitingForApproval, so 8 paused approvals block new work; a routine with a null callback is marked successful and skipped. TaskSuggestion race with dismiss.
- **Dead/unreferenced:** `DestructiveOrExternalTools`, `ProviderKind.AnthropicCompatible` (no adapter), `SupportsRealtimeVoice`, MCP PKCE/OAuth helpers, `LessonPlaybackAndRecorder`/recorder (writes JPEG frames + WAV, never MP4), Vortice refs + HLSL shaders.

---

## 5. Suggested order of attack

1. **Fix the 3D crash and add a smoke path for opening each window.** Start under the debugger with the current uncommitted Studio3D pooling diff; the app's `UnhandledException` handler should also log native/stowed-exception failures (today this one left no crash log).
2. **Truth pass on docs** — README/ARCHITECTURE project map: CPU XAML painter not D3D; GDI capture; NAudio; 22 tools; 90 MCP-capable directory entries; Alt+Space semantics; warm OCR loop.
3. **Make voice approvals actually resume** (checkpoint the voice turn or run the continuation) and unify approval UI state between notch and Work Shelf.
4. **MCP: give the model real tool schemas per server**, check `Enabled`, treat `isError:true` as failure, refresh at startup, validate endpoints; then add browser mutating ops or stop advertising them.
5. **Close the safety holes:** apply the file-creation containment/overwrite rules to `create_windows_shortcut`, resolve file symlink leaves, align TutorOnly/ConfirmEvery wording and gate ordering.
6. **Polish UX:** allow auto-collapse to respect typing, derive expanded height from content, hover expand, clear status/tooltips, add accessible names/selections, show loading/error states.
7. **Tests:** add App-level smoke coverage (window construction / 3D render path) — the current 170 tests cover only pure logic + fakes.

---

## Appendix — evidence

- Build under test: `src/Auther.App/bin/x64/Debug/net10.0-windows10.0.22621.0/Auther.App.exe` (328,704 B, 12/16/2026 14:38:16); newest source edit 14:37:15.
- `dotnet test tests/Auther.Tests/Auther.Tests.csproj -p:Platform=x64 -c Debug --no-build` with `AUTHER_SKIP_LIVE_AUDIO=1` → `Passed! - Failed: 0, Passed: 170, Skipped: 0, Total: 170, Duration: 1 s`.
- Crash event: `Application Error` ID 1000, 12/19/2026 13:28:11.197; `CoreMessagingXP.dll` 10.0.26107.1009; `0xc000027b` @ `0x951d6`; PID 0x4374 = 17268; app path as above; WER `ReportArchive\AppCrash_Auther.App.exe_78dd1fb…` (Report.wer 131,820 B, signature `combase.dll` `800f1000`). Dump: `%LOCALAPPDATA%\CrashDumps\Auther.App.exe.17268.dmp`.
- Trace log `%LOCALAPPDATA%\Auther\auther-trace.log` had no entry for the 13:28 crash; after relaunch it shows two context passes at 13:30:27 and 13:30:56 (~3.1 s each, no stream/turn-complete lines — consistent with the model being unreachable).
- Live UIA trees saved during the pass: `.zwork/app-review/trees/` (settings general/language/voice/microphone/dictation/shortcuts/cursor/agents/mcp, work-shelf-empty, notepad-empty), DB snapshots `.zwork/app-review/auther-db-copy*.db`, pixel/ASCII analysis `.zwork/app-review/analyze.py`.
- The live pass added `"show 3d engine"` to `recent:prompts` (it remains in `recent:prompts`); no profiles, jobs, routines or approvals were created or saved.
