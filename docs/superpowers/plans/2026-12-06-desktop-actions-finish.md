# Desktop actions: finish and fix implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Land the uncommitted desktop-actions work from the December 4 plan, then fix the five bugs a review of that work found.

**Architecture:** No new layers. Fixes stay inside the files that already own the behaviour: `DesktopToolExecutor`, `Win32InputService`, `WindowsScreenReaderService`, `App.xaml.cs` / notepad windows, and `OneBrainSession`.

**Tech Stack:** WinUI 3, .NET 10, Win32 `SendInput`, WinRT OCR, xUnit.

**Spec:** `docs/superpowers/plans/2026-12-04-desktop-actions.md` (the previous plan) and `docs/superpowers/specs/2026-11-30-auther-native-winui3-design.md`.

## State on 2026-12-06 (from review)

- `dotnet test` passes (70 tests). App builds with VS MSBuild x64 (exit 0, no warnings).
- All code for the December 4 plan's tasks 1–3 is present in the working tree but **uncommitted**. That plan's manual Windows checks and timing runs were never recorded. Its "show the outline immediately, then apply each generated section as it arrives" step for lessons is **not done**.
- The working tree also has unrelated changes: Sqlite 10.0.15 bump, Vortice packages removed from `Auther.Drawing`, MCP session re-handshake, `<untrusted_screen_data>` prompt tags, Chrome-first search, job workspace memory, display cache, OCR downscale, and doc rewrites.
- `AGENTS.md` still says "43 tests".

## Global Constraints

- Normalized 0–1000 coordinates per display. Every input action carries the `DisplayInfo` it was resolved against.
- VoiceAuto, ConfirmEvery and TutorOnly decisions apply on every entry point.
- Tests never touch live Win32, OCR or audio. Build the app with `"C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" src/Auther.App/Auther.App.csproj -p:Platform=x64`.
- A tool reports success only after its effect was delivered. Otherwise it returns a failure the model can read.
- Never overwrite text the user typed into the Ink Note unless they asked to replace it.

## Review Focus

- The user types notes, then clicks **Pop notepad** or **Save reply to note**, or says "notepad". Expected: their text survives (task 2).
- The model sends `drag_and_drop` without `from_x`. Expected: a failure, not a drag that starts at the top-left corner (task 3).
- The model sends hotkey `["ctrl","shiftt"]`. Expected: a failure naming `shiftt`, not a bare Ctrl press (task 3).
- The user reads the screen on monitor A, moves the cursor to monitor B, and within 3 s asks to read the screen or draw on a label. Expected: monitor B is read (task 4).
- The user asks "teach me X". Expected: the lesson ends with a filled-in note, not empty headings (task 5).

---

### Task 1: Commit the existing work in reviewable slices

No code changes. This makes later diffs reviewable.

- [ ] **Step 1:** Run `dotnet test tests/Auther.Tests/Auther.Tests.csproj`. Expected: `Passed: 70`.
- [ ] **Step 2:** Stage and commit, in this order, with `git add -p` where one file holds several concerns:
  1. `fix: apply note content when the window opens`: `NotepadCommand` handler, `ApplyNote`/`PlayNoteEffects`, `DispatchNotepadCommandAsync`, and the notepad tests.
  2. `fix: resolve drawing anchors from one screen observation`: `ExecuteDrawAsync`, `ReadFreshScreenAsync`, `DrawElement.DisplayName`, overlay per-display rendering, `ScrollFollowController` display filter, and the drawing tests.
  3. `fix: reject unresolved clicks and surface input failures`: `ExecuteClickAsync`, `TryFindUniqueControlByName`, `TryMatchUniqueQueryInSnapshot`, `SendMouseClick`/`EnsureClickPairInserted`, `GetActiveDisplay`, geometry clamping, UIA per-display filtering, and the click and geometry tests.
  4. `chore: harden tools, prompts and dependencies`: everything else (Sqlite/Vortice package changes, MCP re-handshake, untrusted-data tags, Chrome search, shortcut/file-write validation, browser `ok:false`, job memory, capture caches, OCR downscale).
  5. `docs: update architecture and agent reference`: `AGENTS.md`, `ARCHITECTURE.md`, both plan files, and `.gitignore` for `.playwright-mcp/`. Set the test count in `AGENTS.md` to the real number.
- [ ] **Step 3:** After each commit, run `dotnet build Auther.slnx` with the App project excluded, or run the test command. Expected: green. A slice that fails alone means a hunk is in the wrong commit. Move it.

### Task 2: Ink Note never discards the user's text unasked

**Files:**
- Modify: `src/Auther.Core/OneBrain/DesktopToolExecutor.cs` (`ExecuteNotepadAsync`)
- Modify: `src/Auther.Core/OneBrain/OneBrainSession.cs` (`TryMatchInstantCommand`: make it `internal static`)
- Modify: `src/Auther.App/Windows/InkNotepadWindow.xaml.cs` (`ApplyNote`)
- Modify: `src/Auther.App/Windows/ArcNotchWindow.xaml.cs` (`OnPopNotepadClicked`, `OnSaveReplyToNoteClicked`)
- Test: `tests/Auther.Tests/ReviewFixesTests.cs`

**Bugs:**
- (a) Plain open, or append without a `title`, resets the title to "Ink Note".
- (b) **Pop notepad** writes its welcome text with `append: false` over an open note.
- (c) **Save reply to note** replaces the note with `append: false`.
- (d) The instant command "notepad" with no body replaces the note with boilerplate.

**Interfaces:**
- Produces: `NotepadCommand` receives `title == ""` when the tool call had no title. `ApplyNote(title, markdown, append)` keeps the current title when `title` is blank.

- [ ] **Step 1: Write failing tests**
  - `Notepad_MissingTitle_PassesEmptyTitleToHandler`: execute `manage_notepad` with `{"action":"append","markdown_content":"x"}`. Assert the handler's title is `""`. Assert the result output still names the note (use `"Ink Note"` only in the message).
  - `InstantNotepad_WithoutBody_OpensWithoutContent`: `OneBrainSession.TryMatchInstantCommand("notepad", out var call, out _)`. Parse `call.ArgumentsJson`. Assert `markdown_content == ""` and `action == "open"`.
  - `InstantNotepad_WithBody_StillWritesBody`: `"note buy milk"` gives `markdown_content == "buy milk"`.
- [ ] **Step 2:** Run `dotnet test tests/Auther.Tests/Auther.Tests.csproj --filter FullyQualifiedName~ReviewFixesTests`. Expected: the 2 new title and no-body tests fail.
- [ ] **Step 3:** Implement.
  - Executor: default the title to `string.Empty`.
  - `ApplyNote`: when the title is blank, leave `NoteTitleText` unchanged. A brand-new window keeps the XAML default.
  - Instant router: a bare "notepad", "pop out a notepad" or "open ink note" sends empty `markdown_content`.
  - `OnPopNotepadClicked`: pass the welcome text only when `_app.InkNotepad is null`. Otherwise pass `string.Empty`.
  - `OnSaveReplyToNoteClicked`: use `append: true`.
- [ ] **Step 4:** Rerun the filtered tests. Expected: PASS. Build the App with MSBuild.
- [ ] **Step 5:** Check manually. Type text in a note, click Pop notepad, click Save reply, then say "notepad". Expected: the typed text and the custom title remain, and the reply is appended below.
- [ ] **Step 6:** Commit with `fix: keep user's Ink Note text and title on open and save`.

### Task 3: Typing, hotkeys and drag fail loudly instead of misfiring

**Files:**
- Modify: `src/Auther.Platform/Win32InputService.cs` (`TypeText`, `SendHotkeys`, `DragAndDrop`)
- Modify: `src/Auther.Core/OneBrain/DesktopToolExecutor.cs` (`ExecuteTypeOrHotkey`, `ExecuteDrag`)
- Test: `tests/Auther.Tests/ReviewFixesTests.cs`

**Bugs:**
- (a) `ExecuteDrag` defaults a missing coordinate to 0, so the drag starts from the screen corner.
- (b) `SendHotkeys` silently drops unmapped keys: `["ctrl","shiftt"]` sends a bare Ctrl.
- (c) `TypeText`, `SendHotkeys` and the drag ignore `SendInput`'s inserted count, so input blocked by UIPI (an elevated target window) still reports "Dispatched".
- (d) A partially inserted chord can leave a modifier stuck down.

**Interfaces:**
- Consumes: `TryReadFiniteCoordinate(JsonElement, string, out double)` (already in the executor). The pattern of `EnsureClickPairInserted`.
- Produces:
  - `internal static ushort MapKeyToVk(string key)`: change today's `private` to `internal`. It returns 0 for unknown keys, as today.
  - `internal static void EnsureKeyboardInserted(uint inserted, uint requested, IReadOnlyList<ushort> heldVks, Func<ushort, bool> releaseKey, int nativeError)`: when `inserted < requested`, best-effort release every key in `heldVks`, then throw a `Win32Exception` with the message `"SendInput inserted {inserted} of {requested} keyboard events; input was not retried."`.
  - `IInputService` keeps its `void` signatures. Delivery failure surfaces as an exception, as `ClickAt` does now.

- [ ] **Step 1: Write failing tests**
  - `Drag_MissingCoordinate_FailsWithoutInput`: `{"from_x":100,"to_x":200,"to_y":200}`. Assert `Success == false` and `FakeInput` recorded 0 drags. Add a drag counter to `FakeInput`.
  - `Drag_AllCoordinates_DragsOnceOnActiveDisplay`.
  - `Hotkey_UnknownKey_FailsNamingTheKey`: `{"keys":["ctrl","shiftt"]}`. Assert failure, output contains `shiftt`, and 0 hotkeys sent. The executor validates with `Win32InputService.MapKeyToVk(k) != 0` before calling input.
  - `TypeText_InputThrows_ReportsFailure` and `Hotkey_InputThrows_ReportsFailure`: `FakeInput.TypeException`/`HotkeyException` set. Assert `Success == false` and the output contains the exception message.
  - `KeyboardPartialInsert_ReleasesHeldKeysAndThrows`: `EnsureKeyboardInserted(1, 4, [VK_CONTROL, VK_S], spy, 5)`. Assert the spy released both keys and the call threw a `Win32Exception`. With `inserted == requested`, assert no release and no throw.
- [ ] **Step 2:** Run the filtered tests. Expected: the new tests fail.
- [ ] **Step 3:** Implement.
  - `ExecuteDrag` requires all four finite coordinates.
  - `ExecuteTypeOrHotkey` and `ExecuteDrag` wrap input calls in try/catch and return `"<action> delivery failed: {ex.Message}"`.
  - `TypeText` and `SendHotkeys` check the inserted count. For `TypeText`, `heldVks` is empty: unicode events need no release. `SendHotkeys` passes the modifier VKs.
  - `DragAndDrop` checks `SetCursorPos` and the down/up inserts, releasing the left button if down was inserted and up was not.
- [ ] **Step 4:** Rerun the full suite. Expected: PASS.
- [ ] **Step 5:** Check manually. Run Task Manager elevated, focus it, and ask Auther to type "hi". Expected: a failure that mentions the inserted count. Repeat with Notepad focused. Expected: the text appears.
- [ ] **Step 6:** Commit with `fix: reject incomplete drags and unknown keys, surface typing failures`.

### Task 4: OCR cache never serves another monitor's screen

**Files:**
- Modify: `src/Auther.Platform/WindowsScreenReaderService.cs` (`ReadScreenAsync`)
- Test: `tests/Auther.Tests/ContractsAndPlatformTests.cs`

**Bug:** `ReadScreenAsync` returns the cached snapshot for 3 s even when the active display has changed, so `read_screen_text` and `FindTextBoundsAsync` act on the previous monitor.

**Interfaces:**
- Produces: `internal static bool IsCacheUsable(ScreenReadingSnapshot? cached, DateTimeOffset cachedAt, DateTimeOffset now, string activeDeviceName)`. It returns true only when `cached` is non-null, `now - cachedAt < SnapshotTtl`, and `cached.Display.DeviceName` equals `activeDeviceName` (ordinal, ignoring case).

- [ ] **Step 1: Write failing tests**
  - `OcrCache_SameDisplayWithinTtl_IsUsable`.
  - `OcrCache_DifferentDisplay_IsNotUsable`.
  - `OcrCache_Expired_IsNotUsable`: 3001 ms.
  - `OcrCache_Null_IsNotUsable`.
- [ ] **Step 2:** Run `dotnet test tests/Auther.Tests/Auther.Tests.csproj --filter FullyQualifiedName~ContractsAndPlatformTests`. Expected: compile failure (the method is missing).
- [ ] **Step 3:** Implement `IsCacheUsable`. Call it from `ReadScreenAsync` with `_capture.GetActiveDisplay().DeviceName`.
- [ ] **Step 4:** Rerun. Expected: PASS.
- [ ] **Step 5:** Commit with `fix: invalidate OCR cache when the active monitor changes`.

### Task 5: Lessons end with a filled-in note

**Files:**
- Modify: `src/Auther.Core/OneBrain/OneBrainSession.cs` (`AskAsync`, teach-mode block near line 300, and the return at the end of the turn)
- Test: `tests/Auther.Tests/ReviewFixesTests.cs`

**Gap:** Teach mode opens a note of empty headings (`## Key idea`, `## Steps`…). Nothing fills them unless the model happens to call `manage_notepad`. The December 4 plan required the outline first, then the generated content.

**Interfaces:**
- Consumes: `NotepadCommand` handler (task 1 of the December 4 plan); `PromptIsTeachRequest`.
- Produces: `internal static string BuildLessonNote(string shortTopic, string reply)`. It returns `"# {shortTopic}\n\n{reply.Trim()}"`.

- [ ] **Step 1: Write failing tests**
  - `TeachTurn_ModelDidNotWriteNote_ReplacesOutlineWithReply`: a scripted fake LLM returns plain text `"Step one…"` and no tool calls. Assert the notepad handler's last call is `("open", "Lesson: …", BuildLessonNote(topic, "Step one…"), append: false)`.
  - `TeachTurn_ModelWroteNote_DoesNotOverwrite`: a scripted fake LLM calls `manage_notepad` successfully. Assert no extra handler call follows it.
  - Build the session the way `AgentsAndRoutinesTests.cs:70` does (`new OneBrainSession(llm, tools, capture, uia, audio, secrets, db)`), with its scripted `llm` fake. Do not change production interfaces for the test.
- [ ] **Step 2:** Run the filtered tests. Expected: FAIL.
- [ ] **Step 3:** Implement. In teach mode, record whether any `manage_notepad` call in this turn returned `Success`. Before `return fullReply`, if none did and `fullReply` is non-empty, execute `manage_notepad` once with the `BuildLessonNote` content and the same lesson title. Streaming section-by-section is out of scope: one write at turn end meets "filled-in note" with no partial-markdown parsing.
- [ ] **Step 4:** Rerun. Expected: PASS. Check manually: "teach me binary search" ends with the note holding the lesson.
- [ ] **Step 5:** Commit with `fix: fill the lesson note with the generated lesson`.

### Task 6: Windows verification pass (carried over from the December 4 plan)

- [ ] **Step 1:** Run `dotnet test`: green. MSBuild App x64: succeeds.
- [ ] **Step 2:** Run the December 4 plan's manual checks:
  - Notepad: open a 4,000-character note, append immediately, edit, append again, close and reopen. The first frame shows text and the content matches exactly.
  - Drawing: draw on mixed-DPI monitors (circle by coordinates, two labels, clear). Clicks still pass through the overlay.
  - Calculator: click a named digit. Then try a missing name, a click with the overlay visible, a click on the secondary monitor, and a click in TutorOnly or with approval declined.
- [ ] **Step 3:** Record the median and slowest of 10 runs, before and after, for: note text visible, two labels drawn, named click landed. Write them into `docs/superpowers/plans/2026-12-06-desktop-actions-finish.md` under a new "Results" heading.
- [ ] **Step 4:** Commit with `docs: record desktop-actions verification results`.

---

## Next features (not part of this plan; each needs its own brainstorm)

1. **Click through UI Automation, not the mouse.** FlaUI.UIA3 is now referenced. When `target_name` resolves through UIA, call `InvokePattern`, `TogglePattern` or `SelectionItemPattern` first and fall back to `SendInput`. This works behind overlays, on any monitor, and without moving the user's cursor.
2. **Check that the action worked.** After click, type or hotkey, take one fresh UIA/OCR observation and report what changed: new foreground, value changed, or nothing changed. The model can then retry or stop instead of assuming success.
3. **Open windows on the active monitor.** The notch, Ink Note, Settings, Work Shelf and Studio 3D still use `GetPrimaryDisplay()` for placement and scale. On a two-monitor setup the note opens on the screen the user isn't looking at.
4. **Lesson recording.** `Mp4LessonRecorder` exists in `Auther.Drawing` but nothing calls it. Add "record this lesson" with start/stop in the notch and an output in the Work Shelf. Check first that it still records without the removed `Vortice.MediaFoundation` package.
5. **Edge-Stack pinned cards** (spec milestone 3): pin a note, answer or drawing to the screen edge. No code exists yet.
6. **Type-and-submit in one call.** Add `submit: true` to `type_text_or_hotkey`, which presses Enter only after typing was fully inserted. This replaces the text+keys combination the tool now rejects.

## Results (2026-12-06)

- `dotnet test tests/Auther.Tests/Auther.Tests.csproj`: 104/104 passed after the final-review fix pass.
- VS MSBuild `src/Auther.App/Auther.App.csproj -p:Platform=x64`: succeeded, no compiler warnings.
- Found and fixed beyond the plan: streamed tool-call names were doubled on OpenAI-compatible providers (`82638db`); "open ink note" launched an app instead of the note (`9123738`).
- Manual checks run on the Debug build (single 1920×1080 monitor, Ollama not running):
  - Pass: Pop notepad keeps typed note text; "note …" appends and keeps the title; bare "notepad" keeps the text; Save to note appends the reply under `**Auther**` and keeps the text; a 4,074-character "note …" opens a fresh note with its text already shown.
  - Found (not fixed): a note opened with text shows "0 words" until the text is edited — `OnEditorTextChanged` does not run for text set before the window loads.
  - **Still pending:** elevated-window typing failure (needs a person; UIPI blocks automation), mixed-DPI drawing and Calculator clicks across monitors (need a second monitor), Calculator clicks / TutorOnly / declined approval and the before/after timing runs (need a reachable model).
  - To screenshot Auther, turn off Settings → General "Exclude from capture" and the fullscreen guard; both are on by default.
- Final review fixes: "note …" and teach turns append instead of replacing the note (`4b13c15`); shortcut targets limited to http(s) without control characters (`ba5216f`); tool results tagged as untrusted data (`4e3dce6`); coordinate actions use the display from turn start (`048cfad`); mixed-DPI overlay placement (`6f459de`); browser-bridge test receives bounded (`3dac064`).
