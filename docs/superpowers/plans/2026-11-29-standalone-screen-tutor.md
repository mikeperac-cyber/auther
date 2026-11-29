# Standalone Screen Tutor Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Turn AetherCursor into a standalone Windows screen tutor that works from its installer with no Node server, talks back, points at the right control on any monitor, and runs walkthroughs that verify each step is actually done.

**Architecture:** The React overlay keeps all UI and tool dispatch. In the Tauri runtime every `fetch('/api/...')` path is replaced by an existing or new Tauri command (chat via `stream_chat_turn` + `aether://llm-delta`, audio via `speak_tts`/`transcribe_audio`, keys in Windows Credential Manager). A new pure reducer (`guidedTask.ts`) drives "walkthroughs to done", using a cheap Rust foreground-window signature to decide when to spend an LLM call.

**Tech Stack:** Tauri 2, Rust (windows 0.58, uiautomation 0.16, xcap 0.0.14, keyring 3), React 19, TypeScript, Vitest 5.

**Spec:** `docs/superpowers/specs/2026-11-29-standalone-screen-tutor.md`

## Global Constraints

- All screen geometry crossing LLM/Rust/React stays normalized `0–1000`, clamped (`AGENTS.md` §1).
- Existing IPC command names and payloads keep working; new commands are additive and documented in `AGENTS.md` (Task 7).
- Browser preview (`npm run dev`, `http://localhost:3000`) must behave exactly as before: every Tauri branch is behind `isTauriRuntime()`.
- In Tauri, API keys are never written to `localStorage`; they go through `save_profile(profile, api_key)` / `save_secret` into the existing keyring service used by `llm_router::get_api_key`.
- Snap radius for pointing: `40` normalized units. Guide polling: `750 ms`. Guide check debounce: `1200 ms`. Idle nudge: `60 000 ms`. Max guide steps: `25`. Max model checks per step before a nudge: `3`.
- Gemini in native mode uses the OpenAI-compatible base URL `https://generativelanguage.googleapis.com/v1beta/openai`.
- Baseline before starting: `npx vitest run` → 40 passed; `npx tsc --noEmit` → clean; `cargo check` → fails (missing icon, 3 compile errors). Every task ends with vitest + tsc green, and from Task 1 on, `cargo check` and `cargo test` green.
- The project is not a git repo yet; Task 0 creates it. Commit after each task.

## Review Focus

1. **Esc outside AetherCursor while idle** — pressing Esc in any other app must reach that app. Today `main.rs` registers bare `Escape` as a global shortcut at startup, stealing it system-wide. Pinned by `shouldCaptureEscape` tests in Task 3.
2. **Cancel mid-stream in native mode** — after Esc / abort, no further text or tool calls from that turn may render or execute, even if `aether://llm-delta` events arrive late. Pinned by the late-event test in Task 2.
3. **Secondary monitor left of primary at 150% DPI** (origin `(-2880, 0)`, 2880×1620 physical) — capture, pointer, and overlay click-through must line up there. Pinned by Task 4 tests.
4. **Model points at empty space or inside a large pane** — must not jump to a far control or to the center of a window/pane. Pinned by Task 5 tests.
5. **Guide step that changes nothing in the foreground signature** (ticking a checkbox in the same window) — the user saying "done"/"next" must trigger a check, and 60 s of no change must produce one nudge, not a loop. Pinned by Task 6 tests.

---

### Task 0: Baseline repository

**Files:**
- Modify: `.gitignore`

- [ ] **Step 1:** Ensure `.gitignore` contains `node_modules/`, `dist/`, `src-tauri/target/`, `.env`.
- [ ] **Step 2:** `git init && git add -A && git commit -m "chore: baseline import"`. Expected: commit created, `git status` clean.

---

### Task 1: Native app compiles and launches

**Files:**
- Create: `src-tauri/icons/*` (generated), `src-tauri/capabilities/default.json`
- Modify: `package.json` (devDependency `@tauri-apps/cli@^2`), `src-tauri/src/overlay.rs:28-47`, `src-tauri/src/uia.rs:11-33`

**Interfaces:**
- Produces: a `cargo check`/`cargo test`-clean crate that later tasks add `#[cfg(test)] mod tests` blocks to.

- [ ] **Step 1: Reproduce.** `cd src-tauri && cargo check`. Expected: FAIL, `icons/icon.ico not found`.
- [ ] **Step 2: Icons + CLI.** `bun add -d @tauri-apps/cli@^2`, then `npx tauri icon <1024px png>` (any square placeholder PNG is fine; put the source at `src-tauri/icons/app-icon.png`).
- [ ] **Step 3: Capabilities.** Create `src-tauri/capabilities/default.json` granting window `overlay`: `core:default`, `core:event:default`, `core:window:default`, `core:window:allow-set-position`, `core:window:allow-set-size`, `global-shortcut:default`. Without this, frontend `listen()` calls are rejected at runtime.
- [ ] **Step 4: Fix compile errors.** `cargo check` now reports:
  - `overlay.rs:47` — `HWND` (`*mut c_void`) is not `Send`. Move `raw_hwnd: isize` into the thread closure and rebuild `HWND(raw_hwnd as *mut _)` inside it.
  - `uia.rs:31-32` — matcher builder type mismatch against uiautomation 0.16. Make it compile with the smallest change (Task 4 rewrites the root selection); remove the unused `TreeScope` import.
- [ ] **Step 5: Verify.** `cargo check` and `cargo test` → PASS (0 tests is fine). `npx tauri dev` → transparent always-on-top overlay appears, clicks pass through to the desktop, tray menu shows, Alt+Space opens the voice HUD (check DevTools console: no permission errors for `listen`).
- [ ] **Step 6: Commit.** `git commit -am "fix(native): make Tauri build compile and launch"` (add new files).

---

### Task 2: Native chat transport, tools, and key storage

**Files:**
- Create: `src/lib/nativeChat.ts`, `src/lib/__tests__/nativeChat.test.ts`
- Modify: `src/lib/runtimeBridge.ts` (`streamAssistantChat`, `fetchModelsForProfile`, `fetchGeminiStatus`), `src/App.tsx` (both `onSaveProfiles` handlers, ~L3160 and ~L3513; `/api/web/search` ~L1404; `/api/workspace/files` ~L1436), `src/lib/toolDispatcher.ts` (~L884, ~L934, ~L955), `src-tauri/src/types.rs`, `src-tauri/src/llm_router.rs`, `src-tauri/src/main.rs`

**Interfaces:**
- Consumes: `invokeTauri`, `isTauriRuntime`, `StreamHandlers`, `OPENAI_TOOLS_SCHEMA`.
- Produces (TS, `nativeChat.ts`):
  - `interface NativeChatMessage { role: 'system' | 'user' | 'assistant'; content: string; imageBase64?: string }`
  - `toNativeMessages(messages: Array<Record<string, unknown>>): NativeChatMessage[]`
  - `resolveNativeProfile(p: ProviderProfile): ProviderProfile`
  - `streamTauriChat(params: { profile: ProviderProfile; messages: Array<Record<string, unknown>>; tools?: Array<Record<string, unknown>>; signal: AbortSignal; handlers: StreamHandlers }): Promise<void>`
  - `syncProfilesToNative(next: ProviderProfile[], previous: ProviderProfile[]): Promise<ProviderProfile[]>` — returns the profiles with `apiKey: ''`, for localStorage.
- Produces (Rust): `ChatTurnRequest.tools: Option<serde_json::Value>`; `ProviderKind::Gemini`; commands `cancel_chat_turn(turn_id: String) -> Result<(), String>` and `save_secret(key_id: String, value: String) -> Result<(), String>` (same keyring service/entry scheme as `get_api_key`, so `get_api_key("audio:tts")` works).

- [ ] **Step 1: Write failing TS tests** in `nativeChat.test.ts` (mock `@tauri-apps/api/core` `invoke` and `@tauri-apps/api/event` `listen` with `vi.mock`):
  - `toNativeMessages` collapses `[{type:'text',text:'a'},{type:'image_url',image_url:{url:'data:image/jpeg;base64,QUJD'}}]` to `{role:'user',content:'a',imageBase64:'QUJD'}`.
  - a `role:'tool'` message `{role:'tool',name:'click_ui_element',content:'ok'}` becomes `{role:'user',content:'Tool result (click_ui_element): ok'}`.
  - an assistant message with `tool_calls` and empty content becomes `{role:'assistant',content:'[called click_ui_element]'}`.
  - `resolveNativeProfile({kind:'gemini',baseUrl:'/api/gemini',...})` → `baseUrl === 'https://generativelanguage.googleapis.com/v1beta/openai'`, `capabilities.nativeTools === true`; non-gemini profiles returned unchanged (same reference).
  - `streamTauriChat`: invokes `stream_chat_turn` with `request.tools` equal to the passed tools and a `turnId`; emitted events `{turn_id, delta_text:'Hi'}` then `{turn_id, tool_call:{id,name,arguments_json}}` then `{turn_id, done:true}` call `onDeltaText('Hi')`, `onToolCall({id,name,argumentsJson})`, `onDone()` in order; events with another `turn_id` are ignored.
  - **Late-event test (Review Focus 2):** after `controller.abort()`, `cancel_chat_turn` is invoked with the turn id, the unlisten fn is called, and a subsequent `{delta_text:'late'}` event for that turn does **not** call `onDeltaText`.
  - an `{error:'Provider HTTP 401'}` event calls `onError('Provider HTTP 401')` and unlistens.
  - `syncProfilesToNative([a,b],[a,c])` invokes `save_profile` for `a` and `b` with `apiKey` passed separately as `api_key` and stripped from `profile`, invokes `delete_profile` for `c`, and returns profiles whose `apiKey === ''`.
- [ ] **Step 2:** `npx vitest run src/lib/__tests__/nativeChat.test.ts` → FAIL (module not found).
- [ ] **Step 3: Implement `nativeChat.ts`.** `streamTauriChat` subscribes to `aether://llm-delta` *before* invoking `stream_chat_turn`, and keeps a local `finished` flag checked first in the listener so late events are dropped.
- [ ] **Step 4:** Re-run → PASS.
- [ ] **Step 5: Write failing Rust tests** in `llm_router.rs` `mod tests`:
  - `deserializes_frontend_profile`: a JSON literal copied from the TS `ProviderProfile` shape in `src/types.ts` (camelCase, `kind:"gemini"`) deserializes into `ProviderProfile`.
  - `uses_request_tools`: `build_chat_payload(&profile, &messages, Some(json!([{"type":"function","function":{"name":"guide_task"}}])))` puts exactly that array in `payload["tools"]`; with `None`, no `tools` key.
- [ ] **Step 6: Implement Rust.** Extract `fn build_chat_payload(profile: &ProviderProfile, messages: &[ChatMessage], tools: Option<serde_json::Value>) -> serde_json::Value` from `stream_chat_turn`; delete `openai_tool_definitions()` (the frontend schema is the single source). Add `ProviderKind::Gemini`. Track running turns in `static TURNS: Mutex<HashMap<String, tokio::task::AbortHandle>>` (or a `CancellationToken`), have `cancel_chat_turn` abort and remove it. Register `cancel_chat_turn` and `save_secret` in `main.rs`.
- [ ] **Step 7: Route call sites in Tauri.**
  - `streamAssistantChat`: when `isTauriRuntime()`, call `streamTauriChat` with `resolveNativeProfile(profile)` (no Gemini server fallback in native).
  - `fetchModelsForProfile` → `invokeTauri('fetch_models', {profileId})`; `fetchGeminiStatus` → configured when `fetch_models` for the gemini profile succeeds.
  - Both `onSaveProfiles` handlers in `App.tsx`: in Tauri, `localStorage` gets the result of `syncProfilesToNative(next, profiles)`.
  - `google_search` sites (`App.tsx` ~L1404, `toolDispatcher.ts` ~L884): Tauri → `execute_tool_call('google_search', …)`. Workspace-file sites (`App.tsx` ~L1436, `toolDispatcher.ts` ~L934/~L955): Tauri → `execute_tool_call('create_files_or_code', …)` / skip listing when it is preview-only.
- [ ] **Step 8: Verify.** `npx vitest run`, `npx tsc --noEmit`, `cargo test` → PASS. `grep -n "fetch('/api/" src -r` → every remaining hit is inside a `!isTauriRuntime()` branch or in `audioEngine.ts` (Task 3).
- [ ] **Step 9: Commit.** `git commit -am "feat(native): route chat, models, search through Tauri; keys in Credential Manager"`

---

### Task 3: Native voice — playable TTS, STT, interruptible, scoped Esc

**Files:**
- Create: `src/lib/escapeScope.ts`, `src/lib/__tests__/escapeScope.test.ts`
- Modify: `src/lib/audioEngine.ts` (`speakText` ~L146-226, STT ~L390-430), `src/App.tsx` (state → `set_escape_hotkey`), `src/components/SettingsModal.tsx` (save audio keys), `src-tauri/src/audio.rs`, `src-tauri/src/main.rs`

**Interfaces:**
- Consumes: `save_secret` (Task 2), `playAudioBlob`, `stopAllSpeech`.
- Produces:
  - Rust `speak_tts(profile_id, text, audio_config) -> Result<Option<String>, String>` — `Some(base64 mp3)` for `openai_compat`, `None` otherwise.
  - Rust `transcribe_audio` returns `Err(STT_NOT_CONFIGURED)` when STT is not `openai_compat`, with `const STT_NOT_CONFIGURED: &str = "Speech-to-text isn't set up. Choose an OpenAI-compatible STT (OpenAI, Groq, or a local faster-whisper server) in Settings → Voice.";`
  - Rust command `set_escape_hotkey(enabled: bool) -> Result<(), String>`.
  - TS `shouldCaptureEscape(s: { listening: boolean; speaking: boolean; streaming: boolean; guideActive: boolean; drawingCount: number }): boolean`.

- [ ] **Step 1: Failing tests.**
  - TS `escapeScope.test.ts`: all-false/0 → `false` (**Review Focus 1**); each single flag true → `true`; `drawingCount: 2` → `true`.
  - Rust `audio.rs` `mod tests`: `transcribe_audio` with `stt_mode:"gemini"` returns `Err(STT_NOT_CONFIGURED)`; `speak_tts` with `tts_mode:"web"` returns `Ok(None)`.
- [ ] **Step 2:** Run both → FAIL.
- [ ] **Step 3: Implement.**
  - `audio.rs`: return the TTS bytes base64-encoded; **delete the PowerShell/SAPI fallback** (WebView2's `speechSynthesis` already covers it and is cancellable via the existing `stopAllSpeech`).
  - `audioEngine.ts`: in Tauri, `openai_compat` TTS → `invokeTauri('speak_tts', {profileId:'audio:tts', …})`, decode to a `Blob` of type `audio/mpeg`, `playAudioBlob`; `gemini` TTS falls through to `speechSynthesis`. STT in Tauri → `invokeTauri('transcribe_audio', {profileId:'audio:stt', …})`; on error, surface the message through the existing error/caption UI (not an empty transcript).
  - `SettingsModal.tsx`: in Tauri, saving voice settings calls `save_secret('audio:tts', ttsApiKey)` / `save_secret('audio:stt', sttApiKey)` and clears the keys from persisted config.
  - `main.rs`: stop registering `Escape` at startup; `set_escape_hotkey(true|false)` registers/unregisters it (idempotent). `App.tsx`: a `useEffect` on the five inputs calls `set_escape_hotkey(shouldCaptureEscape(...))` when it changes.
- [ ] **Step 4:** Run tests → PASS. `npx tsc --noEmit`, `cargo test` → PASS.
- [ ] **Step 5: Manual check (`npx tauri dev`, Express server stopped).** With an OpenAI TTS key: ask a question → answer is heard; Esc during speech → silent within ~200 ms. With STT unset: hold Alt+Space and speak → the not-configured message appears. While idle, Esc in Notepad still deselects/closes dialogs normally.
- [ ] **Step 6: Commit.** `git commit -am "feat(native): audible TTS, native STT, interruptible speech, Esc only while active"`

---

### Task 4: Accurate screen context on any monitor and DPI

**Files:**
- Create: `src/lib/__tests__/physicalRects.test.ts`
- Modify: `src-tauri/src/capture.rs`, `src-tauri/src/uia.rs`, `src-tauri/src/overlay.rs`, `src-tauri/src/main.rs` (wake handler), `src/lib/coordinates.ts`, `src/App.tsx` (`registerInteractiveBounds` ~L437)

**Interfaces:**
- Produces (Rust, `capture.rs`): `pub fn pick_monitor(cursor: (i32, i32), monitors: &[(i32, i32, u32, u32)]) -> usize`; `pub fn to_norm(px: i32, py: i32, origin: (i32, i32), size: (u32, u32)) -> NormalizedPoint`. `OverlayHitState` gains `monitor_rect: Mutex<(i32, i32, u32, u32)>`.
- Produces (Rust, `uia.rs`): `pub fn rank_controls(all: Vec<UiaElementSummary>, cursor: &NormalizedPoint, limit: usize) -> Vec<UiaElementSummary>`.
- Produces (TS, `coordinates.ts`): `toPhysicalRect(r: { x: number; y: number; w: number; h: number }, dpr: number, windowOrigin: { x: number; y: number }): PixelRect`.

- [ ] **Step 1: Failing tests.**
  - Rust: `pick_monitor((-100, 500), &[(0,0,1920,1080), (-2880,0,2880,1620)]) == 1`; a cursor outside all monitors → `0`; `to_norm(-1440, 810, (-2880,0), (2880,1620))` → `(500, 500)`; values beyond the edge clamp to `1000`.
  - Rust: `rank_controls` with 50 elements returns 40, nearest-to-cursor (by rect center) first; zero-area rects are dropped.
  - TS (**Review Focus 3**): `toPhysicalRect({x:10,y:20,w:100,h:50}, 1.5, {x:-2880,y:0})` → `{x:-2865,y:30,w:150,h:75}`; at `dpr 1`, origin `{0,0}` → unchanged.
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3: Implement.**
  - `capture.rs`: capture the monitor `pick_monitor(GetCursorPos, Monitor::all())`; payload origin/size are that monitor's physical values.
  - `uia.rs`: root = `automation.element_from_handle(GetForegroundWindow())`; `active_window_title` = that element's name; collect interactive descendants (Button, Edit, MenuItem, TabItem, CheckBox, ComboBox, ListItem, Hyperlink, TreeItem) with rects normalized to the captured monitor via `to_norm`; return `rank_controls(..., 40)`.
  - `overlay.rs`/`main.rs`: on Alt+Space, before emitting `aether://hotkey-wake`, move/resize the overlay window to the picked monitor (physical position/size) and store it in `monitor_rect`; the cursor-stream normalization uses `monitor_rect` instead of `SM_CXSCREEN/SM_CYSCREEN`.
  - `App.tsx` `registerInteractiveBounds`: in Tauri, convert with `toPhysicalRect(rect, devicePixelRatio, windowOrigin)`; `windowOrigin` comes from `getCurrentWindow().outerPosition()` refreshed on each wake.
- [ ] **Step 4:** Tests → PASS; `cargo test`, `npx tsc --noEmit` → PASS.
- [ ] **Step 5: Manual check.** With a second monitor (or Windows display scaling at 150%): Alt+Space on each monitor → HUD and pointer appear on that monitor; hovering the HUD makes it clickable, elsewhere clicks pass through. Ask "where is the Save button?" in Notepad → pointer lands on it.
- [ ] **Step 6: Commit.** `git commit -am "feat(native): capture monitor under cursor, foreground-window UIA, DPI-correct hit-testing"`

---

### Task 5: Snap model points to real controls

**Files:**
- Create: `src/lib/uiaSnap.ts`, `src/lib/__tests__/uiaSnap.test.ts`
- Modify: `src/lib/toolDispatcher.ts` (`draw_on_screen` pointer/circle handling and `click_ui_element` with `x`/`y`)

**Interfaces:**
- Consumes: `UiaElementSummary`, `rectCenterNorm` (`src/lib/notepadSteps.ts`), `ToolExecutionContext` (must expose current `uiaElements`; add the field if absent).
- Produces: `snapPointToUia(p: NormalizedPoint, els: UiaElementSummary[], maxDist = 40): { point: NormalizedPoint; element?: UiaElementSummary }`.

- [ ] **Step 1: Failing tests** (**Review Focus 4**):
  - point inside a Button `{x:100,y:100,w:40,h:20}` → that button's center `(120,110)`.
  - point inside both a Pane `{0,0,1000,1000}` and a Button inside it → the Button.
  - point inside only a `Pane`/`Window`/`Document`/`Group` → unchanged, no element.
  - point 30 units from the nearest Button edge-center → snapped; 60 units away → unchanged.
  - empty element list → unchanged.
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3: Implement** — smallest containing non-container element wins; else nearest center within `maxDist` (Euclidean in normalized space); container types listed above are never targets.
- [ ] **Step 4:** Apply in `toolDispatcher.ts`: `pointer` x/y, `circle` center, and `click_ui_element` x/y go through `snapPointToUia`; if snapped and the element has a name and the element had no `label`, use the element name as the label.
- [ ] **Step 5:** `npx vitest run` → PASS (including existing `dispatchToolCall` tests).
- [ ] **Step 6: Commit.** `git commit -am "feat: snap pointer and click targets to nearest UIA control"`

---

### Task 6: Walkthroughs that check you did it (`guide_task`)

**Files:**
- Create: `src/lib/guidedTask.ts`, `src/lib/useGuidedTask.ts`, `src/lib/__tests__/guidedTask.test.ts`, `src-tauri/src/foreground.rs`
- Modify: `src/lib/toolDispatcher.ts` (`OPENAI_TOOLS_SCHEMA`, dispatch, tutor-only allowlist), `src/App.tsx` (mount hook, route voice utterances during a guide), `src-tauri/src/main.rs` (command + tutor-only allowlist), `src/types.ts`

**Interfaces:**
- Consumes: `streamAssistantChat`, `captureScreenContext`, `snapPointToUia` (Task 5), `speakText`, `shouldCaptureEscape` input `guideActive` (Task 3).
- Produces:
  - Rust `get_foreground_signature() -> ForegroundSignature { window_title: String, process_name: String, focused_name: String }` (camelCase over IPC). Must not capture pixels.
  - TS types in `src/types.ts`:
    ```ts
    export interface ForegroundSignature { windowTitle: string; processName: string; focusedName: string }
    export interface GuideStep { instruction: string; target?: NormalizedPoint; targetLabel?: string }
    export type GuideStatus = 'showing' | 'checking' | 'done' | 'abandoned';
    export interface GuideState { status: GuideStatus; goal: string; stepIndex: number; step: GuideStep; baseline: ForegroundSignature | null; lastCheckAt: number; lastChangeAt: number; checksThisStep: number; nudged: boolean }
    export type GuideEvent =
      | { type: 'signature'; sig: ForegroundSignature; now: number }
      | { type: 'user_done'; now: number }
      | { type: 'verdict'; status: 'done' | 'not_yet' | 'goal_complete' | 'stuck'; nextStep?: GuideStep; sig: ForegroundSignature | null; now: number }
      | { type: 'tick'; now: number }
      | { type: 'abandon' };
    export type GuideEffect = 'check' | 'nudge' | 'show_step' | 'finished' | null;
    ```
  - `startGuide(goal: string, first: GuideStep, sig: ForegroundSignature | null, now: number): GuideState`
  - `reduceGuide(s: GuideState, e: GuideEvent): { state: GuideState; effect: GuideEffect }`
  - `isGuideAdvanceUtterance(text: string): boolean`
  - Tools (JSON schema in `OPENAI_TOOLS_SCHEMA`):
    - `guide_task`: `{ goal: string, first_step: { instruction: string, target?: {x,y}, target_label?: string } }`
    - `report_guide_step`: `{ status: 'done'|'not_yet'|'goal_complete'|'stuck', feedback?: string, next_step?: { instruction, target?, target_label? } }`

- [ ] **Step 1: Failing reducer tests** (`guidedTask.test.ts`), with `sigA = {windowTitle:'Untitled - Notepad',processName:'notepad.exe',focusedName:'Text editor'}` and `sigB` differing only in `windowTitle`:
  - `startGuide` → `status 'showing'`, `stepIndex 0`, `baseline sigA`.
  - `signature sigA` (unchanged) → no effect.
  - `signature sigB` at `now = lastCheckAt + 1200` → `status 'checking'`, effect `'check'`; at `+1199` → no effect.
  - while `'checking'`, `signature` and `user_done` → no effect (one check in flight).
  - **Review Focus 5:** `user_done` while `'showing'` → `'check'` immediately, ignoring the 1200 ms debounce.
  - `verdict done` with `nextStep` → `stepIndex 1`, `step === nextStep`, `status 'showing'`, `baseline = verdict.sig`, `checksThisStep 0`, effect `'show_step'`.
  - `verdict done` without `nextStep` and `verdict goal_complete` → `status 'done'`, effect `'finished'`.
  - `verdict not_yet` → `'showing'`, `checksThisStep + 1`, baseline updated; the third consecutive `not_yet` → effect `'nudge'`.
  - `verdict stuck` → `'showing'`, effect `'nudge'`.
  - **Review Focus 5:** `tick` at `lastChangeAt + 60000` while `'showing'` → `'nudge'` once (`nudged = true`); a second tick → no effect; a later `signature` change resets `nudged`.
  - `verdict done` that would make `stepIndex === 25` → `status 'done'`, effect `'finished'`.
  - `abandon` from any status → `'abandoned'`, effect `null`.
  - `isGuideAdvanceUtterance`: `'done'`, `'ok next'`, `"I did it"`, `'what now?'` → `true`; `'how do I export a pdf'` → `false`.
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3: Implement `guidedTask.ts`** (pure; no timers, no IO).
- [ ] **Step 4:** Run → PASS.
- [ ] **Step 5: Rust signature + safety.** `foreground.rs`: `GetForegroundWindow` → `GetWindowTextW`, process exe name via `GetWindowThreadProcessId` + `QueryFullProcessImageNameW` (add the `Win32_System_ProcessStatus`/needed `windows` features), focused element name via `UIAutomation::get_focused_element()`. Non-Windows stub returns empty strings. Register the command. Add `guide_task` and `report_guide_step` to the tutor-only allowlist in `execute_tool_call` and to the TS safety gate. Rust test: `execute_tool_call`'s allowlist function (extract `fn allowed_in_tutor_only(name: &str) -> bool`) returns `true` for both new tools and `false` for `click_ui_element`.
- [ ] **Step 6: Implement `useGuidedTask.ts`** — `useGuidedTask(deps: { profile: ProviderProfile; getUia: () => UiaElementSummary[]; draw: (els: DrawElement[]) => void; speak: (text: string) => void; maxEdge: 768 | 1280 | 1568 }): { active: boolean; start: (goal: string, first: GuideStep) => void; userDone: () => void; abandon: () => void }`:
  - while `status === 'showing'`: poll `get_foreground_signature` every 750 ms (browser preview: skip polling; rely on `user_done` and `tick`), and dispatch `tick` every 5 s.
  - on `'show_step'`/start: clear drawings, draw a `pointer` at `snapPointToUia(step.target)` labelled `targetLabel`, speak `instruction`.
  - on `'check'`: `captureScreenContext`, then one `streamAssistantChat` turn with a system message stating the goal, step number, and current instruction, and `tools` limited to `report_guide_step` and `draw_on_screen`; the `report_guide_step` call becomes a `verdict` event (with a fresh signature). Any error → `verdict not_yet` so the guide never hangs in `'checking'`.
  - on `'nudge'`: speak `feedback` if present, else `"Still with me? Say 'done' when you've finished, or ask me anything."`.
  - on `'finished'`: clear drawings, speak `"That's it — you're done."`.
- [ ] **Step 7: Wire up.** `toolDispatcher.ts`: `guide_task` calls the hook's `start` (via `ToolExecutionContext`); `report_guide_step` outside an active guide returns `{ok:false, summary:'No active guide'}`. `App.tsx`: while a guide is active, a final transcript where `isGuideAdvanceUtterance` is true calls `userDone()` instead of starting a normal turn; Esc and "stop" call `abandon()`; pass `guideActive` into `shouldCaptureEscape`. Add one line to `buildSystemPrompt`: when the user wants to learn how to do something in an app, prefer `guide_task` over a one-shot answer.
- [ ] **Step 8: Verify.** `npx vitest run`, `npx tsc --noEmit`, `cargo test` → PASS. Manual (`npx tauri dev`): "teach me how to change the font in Notepad" → pointer on Format/Edit menu; open it → within ~2 s the next step is shown without saying anything; tick an option that changes nothing visible and say "done" → next step; Esc → guide ends, drawings cleared.
- [ ] **Step 9: Commit.** `git commit -am "feat: guide_task walkthroughs that verify each step"`

---

### Task 7: Contracts, docs, and standalone installer check

**Files:**
- Modify: `AGENTS.md` (§2 tools: add `drag_and_drop`, `spawn_agent`, `gmail_action`, `pin_companion_cursor`, `start_teaching_lesson`, `show_3d_explainer`, `guide_task`, `report_guide_step` — the "9 tools" line becomes the actual count; §3: add `cancel_chat_turn`, `save_secret`, `set_escape_hotkey`, `get_foreground_signature`, `ChatTurnRequest.tools`, `speak_tts` return type; §4: tutor-only allows `guide_task`/`report_guide_step`), `README.md` (native build needs no Node server; STT options), `ARCHITECTURE.md` (native path diagram: no Express in production).

- [ ] **Step 1:** Update the three docs as listed.
- [ ] **Step 2: Build.** Stop any `npm run dev`. `npx tauri build` → NSIS installer under `src-tauri/target/release/bundle/nsis/`.
- [ ] **Step 3: Standalone smoke test** (installed app, no Node process running — confirm with Task Manager):
  - add an OpenAI-compatible profile with a key → key is absent from `localStorage` (DevTools → Application) and the profile works after restart;
  - Alt+Space → ask about the screen → spoken answer + pointer on the right control;
  - `guide_task` flow from Task 6 Step 8 works;
  - Esc in another app while AetherCursor is idle behaves normally.
- [ ] **Step 4: Commit.** `git commit -am "docs: update contracts for standalone native runtime"`

---

## Later plans (out of scope here)

1. **Realtime speech-to-speech** (gpt-realtime / Gemini Live style) replacing record → STT → chat → TTS; the current `realtimeWsEnabled` path is text-only.
2. **macOS port** (ScreenCaptureKit, AX API in place of UIA, `NSPanel` overlay).
3. **Session memory** (short text summaries per app, opt-in, deletable), routines, accounts/quotas.
