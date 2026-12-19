# Auther workspace audit — improvements and fixes

---

## Fix status — 2026-12-16

All items below were implemented (48 files changed, +2,191/−693, plus `tests/Auther.Tests/StabilityFixesTests.cs` with 19 regression tests). `dotnet test`: **170 passed / 0 failed**, no analyzer warnings. `Auther.App` builds with VS MSBuild: 0 errors, 0 warnings. Deferred as non-defects: splitting the 1,146-line `ReviewFixesTests.cs` by component, and enabling `TreatWarningsAsErrors`.

Integration notes: `legacy/` was moved out of the repository to `C:\Users\MIKE\Documents\auther-legacy-tauri` (97 tracked files deleted from the working tree; history retains them). `DisplayArea.Changed` does not exist in the installed Windows App SDK, so the overlay polls display topology once per second while rendering. The browser bridge received two lead fixes beyond the agent's work: `MemoryStream.GetBuffer()` on a non-publicly-visible stream killed the receive loop, and a `CloseAsync` racing a live receive loop deadlocked disposal.

---


Date: 2026-12-15 · Branch: `codex/responsive-desktop-actions` · Scope: all 9 projects (~19.4k lines C#/XAML), tests, docs, scripts.
Method: full read of the agent core by the lead reviewer plus three parallel reviews (Platform + browser bridge, WinUI shell, Agents/Storage/MCP/LLM/Dictation/Drawing). Every item below cites the file and line that was read. `dotnet test` (x64): **151 passed / 0 failed** in 2 s.

## Priority summary

| Tier | Count | Theme |
|---|---|---|
| High | 6 | Deadlock, zombie jobs, unrestricted file writes, brittle tool-call parsing, double approval, profile not persisted |
| Medium | 21 | Secrets hygiene, prompt-injection persistence, lifecycle/disposal, stream parsing, Win32 hook reliability |
| Low / hygiene | 30+ | UX heuristics, perf allocations, dead code, docs drift, repo hygiene, test quality |

---

## High — fix first

### H1. One failed capture call permanently deadlocks every later turn
`src/Auther.Core/OneBrain/OneBrainSession.cs:268-293` — `AskAsync` acquires `_askLock`, then calls `_capture.GetActiveDisplay()` at line 275 **before** entering the `try/finally` that releases the lock. If that Win32 call throws once, the semaphore is never released, `IsTurnActive` stays true, and every subsequent voice/typed turn hangs until restart.
**Fix:** move `_tools.TurnDisplay = _capture.GetActiveDisplay();` inside the `try`, or wrap it in its own try/catch with a primary-display fallback.

### H2. Jobs are left `Running` forever when anything throws; eight zombies block all new jobs
`src/Auther.Agents/AutonomousJobRunner.cs:134, 152-172` — `RunAgentRoundsAsync` handles only the in-band `chunk.Error` case. An `OperationCanceledException` (including the router's 3-minute HttpClient timeout mid-stream), `HttpRequestException`, workspace I/O error, or any exception escaping a tool handler (see H4) propagates with the job still persisted as `Running`. Callers are fire-and-forget (`_ = Jobs.StartJobAsync`), and `src/Auther.App` has no startup sweep for `Running` jobs. Zombies count toward the 8-job limit, so after eight incidents every new job is refused with "Too many active jobs".
**Fix:** wrap the loop body in try/catch (`OperationCanceledException` → `Cancelled`, else → `Failed` with `Summary = ex.Message`, clear `ConversationStateJson`/`PendingApprovalId`, then `PersistAndNotify`); add a one-time startup sweep marking stale `Running` jobs as `Failed ("interrupted by restart")`.

### H3. VoiceAuto allows file creation in any directory the model names
`src/Auther.Core/OneBrain/DesktopToolExecutor.cs:707-744` — `create_files_or_code` takes `project_dir` straight from the model and calls `Directory.CreateDirectory` / `File.WriteAllText` with no check that it lies under `%LOCALAPPDATA%\Auther\Jobs`. `SafetyPolicyEngine.WouldOverwriteExistingFile` (`SafetyPolicyEngine.cs:153-172`) only gates *overwrites*, so new files can be written anywhere the user can write — including the Startup folder. Because screen, clipboard and tool text are untrusted input, this is the concrete payload for a prompt injection. `SafetyPath.TryResolveContained` (`src/Auther.Core/Safety/SafetyPath.cs`) also does not resolve junctions/symlinks, so a reparse point inside a workspace redirects writes outside the root.
**Fix:** in the executor (not only the policy engine) require `Path.GetFullPath(project_dir)` to be inside the Jobs root (or an explicitly user-approved folder); reject paths containing reparse points or resolve with `ResolveLinkTarget(true)` before the containment check.

### H4. One empty or malformed tool-call argument aborts the whole turn
Chain: `src/Auther.Core/Llm/UniversalLlmRouter.cs:553` finalises a streamed call with `acc.Args.ToString()`, which is `""` when the model sent no arguments or the stream dropped mid-call (the Ollama/fallback paths at :639/:705 only coalesce `null`). Thirteen handlers in `DesktopToolExecutor.cs` call `JsonDocument.Parse(req.ArgumentsJson)` unguarded (e.g. :385, :463, :498, :516, :525, :534, :561, :709, :748, :772, :788, :796, :806). The ReAct loop invokes `ExecuteAsync` with no try/catch (`OneBrainSession.cs:576`), so a `JsonException` escapes: remaining tool calls in the round are skipped, `PhaseChanged(Idle)` never fires (notch stuck on "AgentWorking"), and in background jobs it feeds H2. `Scene3D.ParseFromJson` (`src/Auther.Drawing3D/Scene3D.cs:43-61`) has the same problem with untyped JSON values. Related: `UniversalLlmRouter.cs:740-746` calls `GetString()` on `id`/`name`/`arguments` without checking `ValueKind`, so a JSON `null` field makes the whole delta be dropped, truncating arguments into invalid JSON.
**Fix:** (a) in the router, normalise empty/null argument buffers to `"{}"` and read each SSE field only when `ValueKind == String`; (b) add one `TryParseArguments(req, out JsonDocument)` helper used by every handler and return a failed `ToolExecutionResult` on bad JSON; (c) wrap the `ExecuteAsync` call at `OneBrainSession.cs:576` in try/catch that records the error as the tool observation.

### H5. Approving from two surfaces executes the approved tool twice
`src/Auther.Agents/AutonomousJobRunner.cs:312-315` — `ResolveApprovalAsync` loads the pending row, calls `_db.DeletePendingApproval(pending.Id)` (returns `void`, `src/Auther.Core/Storage/AutherDatabase.cs:393`), then executes the tool with `preApproved: true` and continues the loop for seconds. Both `ArcNotchWindow` and `WorkShelfWindow` render approve buttons for the same rows; a second click during the resume window still finds the row and both invocations run the destructive/external action. The checkpoint path itself is safe (the pending call is dequeued before serialisation), only the hand-off is non-idempotent.
**Fix:** make `DeletePendingApproval` return `ExecuteNonQuery()` and proceed only when exactly one row was deleted; optionally guard `ResolveApprovalAsync` with a `SemaphoreSlim(1,1)`.

### H6. "Save & Activate" model profile silently reverts on restart
`src/Auther.App/App.xaml.cs:111, 593-610` (`EnsureDefaultProfile` returns `LoadProfiles()[0]`), `src/Auther.App/Windows/Settings/ModelsSection.xaml.cs:147-177` (sets `ActiveProfile` in memory only), `src/Auther.Core/Storage/AutherDatabase.cs:97-120` (`INSERT OR REPLACE` + `SELECT … FROM provider_profiles` with no `ORDER BY`). No active-profile id is persisted anywhere. Because `INSERT OR REPLACE` re-inserts the row with a new rowid, after restart the app comes up on whichever profile row is oldest — possibly a different provider, model and API key than the user activated.
**Fix:** persist `ActiveProfileId` in app preferences and resolve the active profile by id on startup; add `ORDER BY rowid` as a stopgap.

---

## Medium — security, reliability, correctness

### Security

- **M-S1. Model-written job summaries become standing system-prompt context, unwrapped.** `OneBrainSession.cs:149` stores `"[Background Job …]: {job.Summary}"` as a memory; `:747` injects memories into the system prompt on the next start without `<untrusted_screen_data>` wrapping. A poisoned summary (derived from web/screen text) becomes a persistent instruction. Wrap job memories in `WrapUntrusted` or store them as `assistant`/`system` data messages rather than standing context.
- **M-S2. "Test Model" can send the active provider's API key to a different URL.** `ModelsSection.xaml.cs:86-125` builds `testProfile = ActiveProfile with { ModelId, BaseUrl, Kind }`, keeping the old `SecretKeyId`, so after switching presets the previous key is sent as a Bearer token to the new endpoint (and a freshly pasted key is ignored). Use a temporary `SecretKeyId` populated from the password box for the test only, or require Save first.
- **M-S3. Plaintext credential buffers are never zeroed.** `src/Auther.Platform/WindowsCredentialStore.cs:17-21, 37-40, 54-56` — managed `byte[]` and the unmanaged blob are released intact. Use `CryptographicOperations.ZeroMemory` in a `finally` and clear the HGlobal before freeing.
- **M-S4. Browser-bridge token persists in a plaintext file; unauthenticated presence probe.** `src/Auther.Core/Browser/BrowserBridgeServer.cs:42-46` writes the token to `%LOCALAPPDATA%\Auther\browser-bridge-token.txt` and never deletes it (`DisposeAsync` has no caller); `:107-114` answers `GET /bridge/` without the token so any local process or web page can detect Auther. Delete the file on dispose/start failure, restrict its ACL, and require the token on the probe (or drop it). Compare the token with `FixedTimeEquals` (:117).
- **M-S5. `CustomHeaders` can hold API keys in plaintext SQLite.** `src/Auther.Contracts/SafetyAndProfiles.cs:149`, persisted via `AutherDatabase.cs:103`. Route header secrets through `ISecretStore` or mask at serialisation.
- **M-S6. Cloud TTS audio URL fetched without validation.** `src/Auther.Platform/WasapiAudioService.cs:693-696` does a blind GET to `output.audio.url`. Require `https` and the configured host.

### Reliability / lifecycle

- **M-R1. Capture-yield re-shows windows that should stay hidden — every 20 s.** `App.xaml.cs:772-800` hides Auther's windows before each capture and then calls `SetWindowVisible(h, true)` for every handle; `WarmScreenContextAsync` (`OneBrainSession.cs:68-98`) triggers this on the idle warmer. The idle-hidden/fullscreen-hidden notch reappears (its `_windowHidden` flag stays true so it is never re-hidden), a hidden companion cursor reappears frozen, and minimized Settings/Work Shelf/Studio windows are restored. Record `IsWindowVisible`/`IsIconic` per handle before hiding and restore only those that were visible and not minimized.
- **M-R2. Seven disposable services are never disposed; browser bridge never stops.** `App.xaml.cs:419-429` disposes only Tray/Hotkeys/ScrollFollower/LocalStt/Audio/mutex. Not disposed: `RoutineScheduler` (30 s timer), `DaVinciStudioRenderer` (D3D11 device), `DrawingFoleySynthesizer`, `AutherDatabase` (SQLite, no WAL checkpoint), `UniversalLlmRouter` (HttpClient), `DictationController`, `McpClientManager` (child processes). `BrowserBridgeServer` has `Start()` but no `Stop()`. Dispose in reverse construction order and add a `Stop()` that cancels the accept loop.
- **M-R3. Every UI-thread exception is marked `Handled`.** `App.xaml.cs:871-875` — an `OutOfMemoryException` or a failed `InitializeComponent` leaves XAML inconsistent and the app running with no feedback. Keep `Handled = true` only for known recoverable types; otherwise show a dialog with Quit.
- **M-R4. 30-minute approval TTL discards durable checkpoints.** `AutherDatabase.cs:403, 425-476` fails jobs whose approval is older than 30 minutes and nulls `ConversationStateJson`, contradicting the documented resume-across-restart behaviour. Make the TTL configurable (days) or re-request approval instead of failing.
- **M-R5. One corrupt JSON row takes down a whole table; no schema versioning.** `AutherDatabase.cs:116, 162, 202, 326, 375, 415, 497` deserialize rows without per-row try/catch (`LoadAgentTemplates` at :238 does it right), so a single bad row breaks `ListJobs`, `CountActiveJobs` and `LoadPendingApprovals`. Enums are stored as ordinals inside JSON, so inserting a new `AgentJobStatus` member remaps stored jobs. Add per-row try/catch, `JsonStringEnumConverter`, and `PRAGMA user_version` migrations.
- **M-R6. Mid-stream LLM errors and truncation are reported as success.** `UniversalLlmRouter.cs:505-536, 562` — a data event carrying an `error` object is ignored (no `choices`), and a stream that ends before `DONE` yields `Done: true, Error: null`, so the round is treated as a complete (empty) answer.
- **M-R7. Push-to-talk chord (Ctrl+Alt) likely fires on release instead of press.** `src/Auther.Platform/GlobalHotkeyService.cs:107-146` evaluates chords with `GetAsyncKeyState` inside the `WH_KEYBOARD_LL` callback, where the current event is not yet reflected. Needs runtime confirmation; fix by tracking modifier down/up edges from the hook's own `vkCode`/`wParam` as the Space/RCtrl path at :161-187 already does.
- **M-R8. Scroll-follow mouse hook is installed on the UI thread and never re-installed.** `src/Auther.Platform/WindowsScrollFollower.cs:23-31` — when the UI thread stalls (streaming, UIA walks) Windows silently removes the `WH_MOUSE_LL` hook and `Start()` will not re-install it because `_hookId` is non-zero. Use a dedicated pump thread as `GlobalHotkeyService` does.
- **M-R9. Synchronous `WM_GETTEXT` to a hung window can block forever.** `src/Auther.Platform/WindowsUiaService.cs:206-209` — use `SendMessageTimeout` with `SMTO_ABORTIFHUNG`.
- **M-R10. Mic-level handler leaks when no microphone is present.** `WasapiAudioService.cs:275-288` subscribes `MicLevelChanged` before `StartRecording()` and outside the try; with no device the subscription (and closure) stays forever and the exception reaches the UI. Same pattern in `MicrophoneSection.xaml.cs:96-126` (`_testingMic` never set, `StopMicTest` becomes a no-op). Subscribe after a successful start / wrap in try-finally.
- **M-R11. `StopSpeaking` cannot cancel in-flight cloud TTS.** `WasapiAudioService.cs:341-358` — lookahead synthesis runs on the worker's `_disposeCts.Token`, not the utterance's linked token, so an ElevenLabs/OpenAI/DashScope request completes (and bills) and is discarded; `:358` can read a disposed token.
- **M-R12. Chrome native-messaging 1 MB limit exceeded by screenshots.** `src/Auther.BrowserHost/Program.cs:109-116` never checks frame size; `browser-extension/background.js:57-60` returns a full-resolution PNG data URL. Chrome kills the port and the caller waits 25 s for a timeout. Capture JPEG/downscale in the extension and refuse frames > 1 MB in the host.
- **M-R13. Concurrent browser-bridge requests fail with "already one outstanding SendAsync".** `BrowserBridgeServer.cs:49-76` — the single WebSocket is shared by the voice loop and job runner with no outbound serialisation. Add a `SemaphoreSlim(1,1)` or an outbound queue.
- **M-R14. Routine runs are consumed even when the callback fails; `TimeOfDay` is never used.** `src/Auther.Agents/RoutineScheduler.cs:23, 81-88` persists `NextRunAt` before awaiting the callback and discards the tick task; `:93-99` computes daily runs as `from.AddDays(1)`, so a 09:00 routine drifts to whenever it last fired.
- **M-R15. `Mp4LessonRecorder.Dispose` leaves the microphone recording.** `src/Auther.Drawing/LessonPlaybackAndRecorder.cs:68-86, 110-113` never calls `_audio.StopRecordingWav()` nor awaits the capture loop.
- **M-R16. MCP client gaps.** `src/Auther.Core/Mcp/McpClientManager.cs:213-223` quotes stdio arguments incorrectly for `CommandLineToArgvW` (trailing backslashes) — use `ProcessStartInfo.ArgumentList`; `:60-66` ignores `tools/list` `nextCursor`; `:443-457` OAuth helper never validates `state`; `:166-188` replaces a crashed session without disposing the old process; `:404` uses `EndOfStream` in an async method (CA2024 warning).
- **M-R17. 90-second OCR warm cache is not keyed to the foreground window.** `OneBrainSession.cs:415-421` reuses `_warmSnap` based on time alone, so an explicit "read the screen" can return text from a window closed up to 90 s ago. Also require `_warmSnap.Foreground.WindowHandle == fg.WindowHandle`.
- **M-R18. Conversation history is mutated from another thread without the turn lock.** `OneBrainSession.cs:150` (`IngestJobReport`) adds to `_history` while `AskAsyncCore` may be enumerating it. Take `_askLock` or enqueue through the UI thread.
- **M-R19. Single-instance guard can kill a healthy hidden instance.** `App.xaml.cs:153-184` treats "no visible window within 3 s" as a ghost and kills the process tree — but an idle-hidden notch with the cursor hidden has no visible window. Signal the wake event first and only kill if no response arrives.

---

## Low — UX, performance, hygiene, docs, tests

### Behaviour / UX

- Greedy instant-command heuristics hijack prompts that needed the model: any prompt starting with `open `/`draw `/`click `/`type ` is executed locally and never falls back to the LLM when it fails ("open the file I mentioned" → "Failed to open 'the file I mentioned'"); any prompt containing `3d` + `show|open|engine|gpu|neural|solar` opens the 3D studio ("show a 3d chart of my sales"). `OneBrainSession.cs:831-908`. Fall back to the model when an instant command fails or when the argument is long/unnatural.
- `SafetyPolicyEngine.Evaluate` fails *open* for unknown tool names in VoiceAuto (`SafetyPolicyEngine.cs:68`); today the executor rejects unknown tools, but any tool added to the executor's switch without being classified is auto-allowed. Prefer an explicit allowlist of VoiceAuto-mutating tools.
- Scroll feedback flies the companion cursor to (500,500) when no hover point was supplied although the scroll happened at the real cursor — `DesktopToolExecutor.cs:892`.
- Safety-mode chip in the notch desyncs from the real mode set in Settings (`ArcNotchWindow.xaml.cs:596-604` vs `AgentsSection.xaml.cs:18-25`); TTS utterances force `Speaking→Idle` and clobber an active job phase (`ArcNotchWindow.xaml.cs:72-77`); phase is tracked by string-comparing `StatusText.Text`.
- Ink Note "Save Markdown" has unguarded file I/O on the UI thread — `InkNotepadWindow.xaml.cs:271-283`.
- Overlay display topology is snapshotted once; marks misplace after a resolution/arrangement change until restart — `DrawingOverlayWindow.xaml.cs:42-50`.
- API keys remain in `PasswordBox.Password` (managed heap + visual tree) after save — `ModelsSection.xaml.cs:170-171`, `VoiceSection.xaml.cs:279-295`, `MicrophoneSection.xaml.cs:84-85`; status text claims "saved" even when the box was empty.
- Learned vocabulary is used as a regex *replacement* string, so `$1`-style sequences are substituted — `DictationController.cs:110-111`.
- Integration catalog one-click configs emit `npx`-style args for the Docker entry and turn native entries into HTTP servers with non-URI endpoints — `IntegrationCatalog.cs:58-65, 89-91, 108`.
- `CompactMessages` never enforces `maxCharsBudget` on its own (turn count only) — `UniversalLlmRouter.cs:657-672`.

### Performance

- `MarkRenderer.cs:41, 94, 103, 131` allocates a new `SolidColorBrush`/`FontFamily("Segoe Print")` per element per frame; `DrawingOverlayWindow.xaml.cs:52, 77-108` renders marks twice per frame and calls `AppWindow.Show` every tick; `Studio3DWindow.xaml.cs:105-115` rebuilds one `Polygon` + brush per triangle on every `PointerMoved`.
- `CleanTextForSpeech` compiles five regexes per sentence — `OneBrainSession.cs:721-726`; cache them as static `GeneratedRegex`.
- Foley playback blocks a thread-pool thread per stroke and creates a `WaveOutEvent` per mark — `DrawingFoleySynthesizer.cs:20-33`.
- Suggestion generation is not single-flight (two panel opens both call the LLM) — `TaskSuggestionService.cs:45-48`.
- `Environment.CurrentDirectory` is changed process-wide for the duration of a model download — `WasapiAudioService.cs:115-129`.

### Platform small items

- `Process.Start` arguments joined without quoting (paths with spaces) — `Win32InputService.cs:135`, `WasapiAudioService.cs:767-768` (edge-tts stdout/stderr also never drained). Use `ArgumentList`.
- Unknown hotkey key names are silently dropped (`["ctrl","bogus"]` sends Ctrl alone) — `Win32InputService.cs:89`.
- UIA3 automation and FlaUI elements are never disposed — `WindowsUiaService.cs:29-41, 99, 107`; `OcrEngine` likewise (process-lifetime, acceptable).
- Tray thread is never joined on exit → possible ghost icon — `SystemTrayService.cs:184-198`.
- Whisper factory can be disposed while a transcription is running on it — `LocalWhisperSttService.cs:76-78`.
- `SpeakSingleUtteranceAsync` duplicates `PlayDequeuedItemAsync` almost line-for-line — `WasapiAudioService.cs:497-537` vs `:347-389`.

### Dead code

- `DaVinciStudioRenderer.cs:28-56` creates a D3D11 device and compiles HLSL at startup but nothing renders with it (`Studio3DWindow` uses the CPU painter); on shader failure the device stays assigned so the next call reports success.
- `ArcNotchWindow.xaml.cs`: `OnExplainScreenClicked` (455), `OnPenDemoClicked` (865), `OnOpenStudio3D` (894), `OnOpenIntegrations` (922) — not referenced by XAML.
- `Geometry3D.cs:12-47` `CatmullRomCurve` and `:50-128` `EarClipping` — no callers. `Geometry.cs:31-32` `PixelRect.Contains` — no callers (and uses inclusive edges, inconsistent with `DisplayInfo.ContainsPixel`).
- `RoutineScheduler.cs:22-24` `autoStart=false` path (no `Start()` exists); `TaskSuggestionService.ShouldGenerate(cachedDay)` always receives null; `McpClientManager.cs:128,133` `_rpcId`/`rpcPayload` unused on the stdio path; `AutherDatabase.Dispose` → `ClearAllPools()` with pooling disabled is a no-op; `ScreenDrawingOverlay.Dispose()` unreachable because it is only held as `IOverlayCanvas`; `manifest.json:12` `activeTab` redundant.

### Repository hygiene and docs

- `legacy/` is **9 GB** on disk with **97 tracked files** (the retired Tauri app; `node_modules`/`target` are ignored but still present). Move it out of the repo or delete it and keep a tag/branch.
- `.zwork/` (5 files) is untracked and not in `.gitignore`; `firebase-debug.log` sits at the repo root. Add both to `.gitignore`.
- Docs drift: README says **104 tests** (actual 151) and "5–6 multi-step loops" (code uses 8 rounds); AGENTS.md also says 104. `ARCHITECTURE.md` describes "~25 services" and `DxgiScreenCaptureService` is actually GDI `CopyFromScreen` (misnomer).
- `scripts/install-auther.ps1:9` hardcodes the VS "18" Community MSBuild path and `:64` still creates a legacy `AetherCursor.lnk` shortcut.
- `Directory.Build.props` sets `TreatWarningsAsErrors=false`; the two current warnings (`CA2024` McpClientManager.cs:404, `xUnit2013` AgentsAndRoutinesTests.cs:232) should be fixed and the flag reconsidered.

### Tests

- `ContractsAndPlatformTests.cs:204-206` constructs a real `WasapiAudioService` and `:250-277` runs the real Whisper engine — against the AGENTS.md convention that tests must not touch live audio/OCR. Mark them `[SkippableFact]`/environment-gated.
- `ReviewFixesTests.cs` is a 1,146-line grab bag (43 facts + 4 theories) with inline fakes at the bottom; split by component (`DesktopToolExecutorTests`, `OneBrainSessionTests`, …).
- Missing coverage for the High items: a tool call with empty/malformed `ArgumentsJson` through the executor; `AskAsync` when `GetActiveDisplay` throws; job loop exception → `Failed`; approval resolution idempotency; active-profile persistence.

---

## What is done well

- Every SQL statement is parameterised; each call opens and disposes its own SQLite connection.
- MCP is default-deny; only `readOnlyHint && !destructiveHint` tools auto-run; bearer tokens come from `ISecretStore` and are never logged.
- Checkpoint resume dequeues the pending tool call before serialising, so completed tools are never re-run (only the approval hand-off is non-idempotent — H5).
- `WrapUntrusted` escapes an embedded closing tag and every tool/OCR/clipboard string flows through it.
- API keys are entered in `PasswordBox`es and go straight to Windows Credential Manager; nothing logs a key.
- The coordinate pipeline is DPI-consistent end to end (PerMonitorV2 manifest → physical-pixel capture/UIA → `CoordinateMath`), and `Geometry.cs` clamps NaN/Infinity, guards zero-size displays and round-trips exactly.
- Native-messaging framing is correct (partial-read loop, bounded length, little-endian); `SendInput` partial delivery is recovered without replaying a click pair; Unicode typing handles surrogate pairs.
- Overlay windows unsubscribe `CompositionTarget.Rendering` on close, background→UI marshalling consistently uses `DispatcherQueue.TryEnqueue`, and hook callbacks are exception-guarded.

---

## Suggested order of work

1. **Stability day (small diffs, big payoff):** H1 lock scope; H2 try/catch + startup sweep; H4 normalise arguments + one parse helper + loop try/catch; H5 rows-affected check; M-R6/M-R17 one-line fixes.
2. **Security:** H3 contain `project_dir` (+ reparse points); M-S1 wrap job memories; M-S2 test-key isolation; M-S3/M-S4 zero buffers and delete the bridge token; M-S5/M-S6.
3. **Lifecycle:** H6 persist active profile; M-R1 visibility restore; M-R2 dispose services + bridge `Stop()`; M-R3 exception policy; M-R4 approval TTL; M-R5 per-row JSON + schema version.
4. **Platform:** M-R7 hotkey edges (verify at runtime), M-R8 hook thread, M-R9 `SendMessageTimeout`, M-R10 mic try/finally, M-R11 TTS token, M-R12 1 MB cap, M-R13 send serialisation, M-R14/M-R15/M-R16.
5. **Hygiene:** remove `legacy/`, ignore `.zwork/`, refresh docs/test counts, make live tests skippable, split `ReviewFixesTests`, fix CA2024, prune dead code.
