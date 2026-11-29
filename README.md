# AetherCursor

**AetherCursor** is an ultra-lightweight AI desktop overlay, precision spring-physics cursor, floating glassmorphic notepad manager, and universal OpenAI-compatible provider hub. It pairs a native **Tauri v2 + pure Rust/Win32** Windows backend (`src-tauri/`) with a **live browser preview studio** (`server.ts` + React/Tailwind) so every tool, voice shortcut, and local or cloud OpenAI-compatible model works out of the box.

---

## Features

- **Instant Voice Hotkey (`Alt + Space` / Customizable):** Plays a crisp synthesized WebAudio activation chime, starts VAD microphone capture, grabs screen context + top 40 interactive controls, and displays the dark obsidian `VoicePill` HUD. Press `Esc` anytime to interrupt speech and clear screen drawings.
- **Universal OpenAI-Compatible Provider Hub:**
  - Connect **any** OpenAI-compatible gateway (`https://openrouter.ai/api/v1`, `https://api.groq.com/openai/v1`, `https://api.deepseek.com/v1`, `https://api.openai.com/v1`, or any custom Base URL + headers).
  - **Local Model Auto-Discovery:** Scans **LM Studio** (`http://localhost:1234/v1`), **Ollama** (`http://localhost:11434/v1`), **Bionic** (`http://localhost:8080/v1` / `:3001/v1`), and **llama.cpp** (`http://localhost:8080/v1`), fetches `/v1/models`, and provides searchable model selection + manual ID entry.
  - **Small Model Support (`<10B`):** Per-profile toggles for **Vision**, **Native Tools**, **Compact Prompt Mode**, configurable screenshot scaling (`768px` / `1280px` / `1568px`), and an incremental `<tool_call>{...}</tool_call>` XML/JSON fallback parser.
- **Adaptive Dark Overlay & Light Paper Notepads:**
  - Translucent dark obsidian `VoicePill`, `AICursor`, SVG `AnnotationLayer`, and `SettingsModal`.
  - Draggable, resizable, multi-tab light paper `FloatingNotepad` cards with Markdown, syntax-highlighted code blocks (1-click Copy), KaTeX math, interactive checkboxes, bidirectional hover coordinate highlighting, and 1-click `.md` export.
- **9 Autonomous Tools & Configurable Safety Modes:** `draw_on_screen`, `manage_notepad`, `open_or_focus_app`, `click_ui_element` (with 220ms target-lock flash), `type_text_or_hotkey`, `switch_screen_or_window`, `google_search`, `create_windows_shortcut`, and `create_files_or_code`.

---

## Quick Start

### 1. Live Web Studio Preview (Node.js)
```bash
npm install
npm run dev
```
Open `http://localhost:3000` in your browser.
- Press `Alt + Space` (or click **Summon**) to wake the voice/text HUD.
- Click **Providers** to scan local servers (`Ollama`, `LM Studio`, `Bionic`, `llama.cpp`) or configure any OpenAI-compatible `Base URL` + `API Key` and click **Refresh Models**.

> **Tip for Local Ollama / LM Studio in Browser Preview:** Ensure CORS is enabled on your local model server (e.g., `OLLAMA_ORIGINS="*"` for Ollama or enable CORS in LM Studio settings) so direct `localhost` browser requests succeed cleanly.

### 2. Native Windows Desktop Build (Tauri v2 + Rust)
The installed app needs no Node server: chat, models, search and voice run through Rust, and API keys live in Windows Credential Manager. Gemini works as a normal key-based profile. Speech-to-text needs an OpenAI-compatible STT endpoint (OpenAI, Groq, or a local faster-whisper server).

On a Windows 10/11 machine with **Rust** (`rustup`), **MSVC Build Tools**, and **WebView2**:
```bash
npm install
npx tauri dev      # Run native click-through Windows overlay in dev mode
npx tauri build    # Compile release Windows installer (.exe / .msi)
```
Inside `src-tauri/`, run Rust verification:
```bash
cd src-tauri
cargo check
cargo test
```

### 3. Run Automated Tests & Build Checks
```bash
npm test          # Vitest unit tests (0-1000 coordinates, XML tool parser, safety gates)
npm run lint      # TypeScript strict check (tsc --noEmit)
npm run build     # Production Vite bundle
```
