# Spec: AetherCursor as a standalone screen tutor (Clicky-class, then better)

## Why
heyclicky.com is an "AI buddy that lives on your computer": press a hotkey, it sees the screen,
you talk, it answers out loud, points at exactly where to click, draws on screen, runs walkthroughs
"all the way to done", and can spawn agents. AetherCursor already has most of the surface area
(overlay, cursor, drawing, notepads, lessons, 15 tools, safety modes, BYO-model hub) but **only works
while the Express dev server is running**. A built installer has no LLM, voice, or search.

## Product goals (this spec)
1. **Standalone native app.** The NSIS installer works with no Node server: chat, vision, TTS, STT,
   and web search all run through Tauri commands. API keys live in Windows Credential Manager, never
   localStorage.
2. **Voice that actually talks.** OpenAI-compatible TTS audio is played (today it is downloaded and
   dropped). `Esc` stops speech within 200 ms on every TTS path, including the SAPI fallback.
   If no STT is configured, the user is told so instead of getting silence.
3. **Points at the right pixel.** Screen context comes from the monitor under the cursor, UIA elements
   come from the foreground window (not the focused leaf), and model-chosen points snap to the nearest
   real UIA control when one is within 40 normalized units. Correct at 100/125/150% DPI and on
   monitors with negative origins.
4. **Walkthroughs to done (the "better" part).** `guide_task` runs a goal as live steps: show one step,
   watch the desktop cheaply (foreground title / focused element / process), and only when something
   changed (or the user says "done"/"next") re-capture and ask the model whether the step is complete
   and what the next one is. Clicky tells you; AetherCursor checks that you did it.

## Non-goals (separate specs later)
- Speech-to-speech realtime voice (gpt-realtime style) — its own plan.
- macOS port.
- Accounts, billing, usage quotas, cloud sync, cross-session memory.
- Rewriting `App.tsx` (3.5k lines) — touch only what each goal needs.

## Constraints
- Keep the `AGENTS.md` contracts: normalized 0–1000 coordinates, existing IPC command names, safety modes.
  New commands/tools are additive and get added to `AGENTS.md`.
- Browser preview (`npm run dev`) keeps working exactly as today.
- Screen is captured only on hotkey, explicit screen-share, or an active `guide_task` the user started.
