# AGENTS.md — AetherCursor Shared Contracts & Engineering Standards

This document encodes the canonical data schemas, normalized coordinate math, IPC commands, event payloads, and tool-calling protocols shared across the Rust backend (`src-tauri/`), the Express preview server (`server.ts`), and the React/TypeScript overlay UI (`src/`).

---

## 1. Normalized `0–1000` Coordinate Contract

All screen-space geometry exchanged between the LLM, Rust backend, and React overlay uses **normalized `0–1000` integer/float coordinates** relative to the active capture viewport (or virtual multi-monitor desktop bounding box):

- `(0, 0)` = Top-left corner of the active capture viewport.
- `(1000, 1000)` = Bottom-right corner of the active capture viewport.
- Values are always clamped to `[0, 1000]` before dispatch.

```ts
export interface NormalizedPoint {
  x: number; // 0..1000
  y: number; // 0..1000
}

export interface NormalizedRect {
  x: number; // 0..1000
  y: number; // 0..1000
  w: number; // 0..1000
  h: number; // 0..1000
}
```

### Physical Pixel Conversion
Given physical monitor origin `(originX, originY)`, physical dimensions `(widthPx, heightPx)`, and DPI `scaleFactor`:
- `pixelX = originX + (normX / 1000) * widthPx`
- `pixelY = originY + (normY / 1000) * heightPx`
- `normX = ((pixelX - originX) / widthPx) * 1000`
- `normY = ((pixelY - originY) / heightPx) * 1000`

---

## 2. Canonical Tool Schemas (Exposed to All LLMs)

Every OpenAI-compatible provider (via native `tools` JSON or `<tool_call>{...}</tool_call>` fallback) exposes these tools (the full list lives in `OPENAI_TOOLS_SCHEMA`, `src/lib/toolDispatcher.ts`, which is also sent to Rust as `ChatTurnRequest.tools`):

1. **`draw_on_screen`**:
   - Input: `{ elements: DrawElement[] }`
   - `DrawElement`:
     - `{ type: "pointer", x: number, y: number, label?: string, color?: string }`
     - `{ type: "box", x: number, y: number, w: number, h: number, label?: string, color?: string }`
     - `{ type: "arrow", from_x: number, from_y: number, to_x: number, to_y: number, label?: string, color?: string }`
     - `{ type: "circle", x: number, y: number, radius: number, label?: string, color?: string }`
     - `{ type: "clear" }`

2. **`manage_notepad`**:
   - Input: `{ action: "open" | "update" | "append" | "close", notepad_id?: string, title?: string, markdown_content?: string, append?: boolean, linked_regions?: Array<{ item_index: number, rect: NormalizedRect }> }`

3. **`open_or_focus_app`**:
   - Input: `{ app_name: string, args?: string[] }`

4. **`click_ui_element`**:
   - Input: `{ target_name?: string, x?: number, y?: number, button?: "left" | "double" | "right" }`

5. **`type_text_or_hotkey`**:
   - Input: `{ text?: string, keys?: string[] }`

6. **`switch_screen_or_window`**:
   - Input: `{ mode: "focus_window" | "move_monitor" | "virtual_desktop_next" | "virtual_desktop_prev", target?: string }`

7. **`google_search`**:
   - Input: `{ query: string, open_in_chrome: boolean }`

8. **`create_windows_shortcut`**:
   - Input: `{ name: string, target: string, arguments?: string, hotkey?: string, location: "desktop" | "start_menu" }`

9. **`create_files_or_code`**:
   - Input: `{ project_dir: string, files: Array<{ path: string, content: string }>, open_in_vscode?: boolean }`

Also: `drag_and_drop`, `spawn_agent`, `gmail_action`, `pin_companion_cursor`, `start_teaching_lesson`, `show_3d_explainer`, and:

10. **`guide_task`**: `{ goal: string, first_step: GuideStep }` — live walkthrough; the app watches the foreground and verifies each step.
11. **`report_guide_step`**: `{ status: "done" | "not_yet" | "goal_complete" | "stuck", feedback?: string, next_step?: GuideStep }` — only used inside a guide check turn.
   - `GuideStep = { instruction: string, target?: NormalizedPoint, target_label?: string }`

Model-chosen points for `draw_on_screen` pointer/circle and `click_ui_element` are snapped to the nearest real UIA control within 40 units (`src/lib/uiaSnap.ts`).

---

## 3. Tauri v2 IPC Commands & Events

### Tauri `invoke` Commands
- `get_profiles() -> Vec<ProviderProfile>`
- `save_profile(profile: ProviderProfile, api_key?: String) -> Result<(), String>`
- `delete_profile(profile_id: String) -> Result<(), String>`
- `probe_local_servers() -> Vec<DiscoveredServer>`
- `fetch_models(profile_id: String) -> Result<Vec<String>, String>`
- `capture_screen_and_uia(max_edge: u32) -> Result<ScreenContextPayload, String>`
- `stream_chat_turn(request: ChatTurnRequest) -> Result<String, String>` (`request.tools`: OpenAI tool schema)
- `cancel_chat_turn(turn_id: String) -> Result<(), String>`
- `save_secret(key_id: String, value: String) -> Result<(), String>` (Credential Manager; `audio:tts`, `audio:stt`)
- `set_escape_hotkey(enabled: bool) -> Result<(), String>` (Esc is global only while something can be interrupted)
- `get_foreground_signature() -> { windowTitle, focusedName }`
- `execute_tool_call(tool_name: String, args_json: String, safety_mode: SafetyMode) -> Result<ToolResult, String>`
- `set_overlay_interactive_rects(rects: Vec<PixelRect>) -> Result<(), String>` (CSS px × `devicePixelRatio`, relative to the overlay client area; Rust adds the window origin)
- `interrupt_all() -> Result<(), String>`
- `speak_tts(profile_id: String, text: String, audio_config: AudioConfig) -> Result<Option<String>, String>` (base64 mp3 for `openai_compat`, else `None` and the WebView speaks)
- `transcribe_audio(audio_base64: String, audio_config: AudioConfig) -> Result<String, String>`

### Tauri Events Emitted to Frontend
- `aether://hotkey-wake` `{ cursor: NormalizedPoint, mode: "voice" }`
- `aether://hotkey-screen-share-toggle` `{ enabled: boolean }`
- `aether://hotkey-escape` `{}`
- `aether://tray-action` `{ action: "activate_voice" | "toggle_screen_share" | "new_notepad" | "open_settings" }`
- `aether://llm-delta` `{ turn_id: string, delta_text?: string, tool_call?: ParsedToolCall, done: boolean, error?: string }`
- `aether://cursor-target-flash` `{ x: number, y: number, button: string }`

---

## 4. Safety Modes

- `voice_auto` (Default): Executes actions immediately with visual pointer feedback; prompts `ActionApprovalToast` (`Approve [Enter]` / `Cancel [Esc]`) before overwriting existing files.
- `confirm_every`: Prompts `ActionApprovalToast` with target preview before every OS click, app launch, shortcut, or file write.
- `tutor_only`: Screen sharing, voice talk-back, `draw_on_screen`, and `manage_notepad` remain active; OS mutation tools are blocked cleanly with an explanation. `guide_task` stays available.
