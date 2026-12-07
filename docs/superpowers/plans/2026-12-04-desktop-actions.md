# Responsive desktop actions implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Open the Ink Notepad with content already visible, reliably mark requested screen targets, and click the intended app control with accurate feedback.

**Architecture:** Keep the instant command router and existing canonical tools. Apply a complete note on the UI thread, resolve drawing anchors against one observation per drawing step, and dispatch native input only after resolving a valid target.

**Tech Stack:** WinUI 3, .NET 10, Windows UI Automation, WinRT OCR, Win32 input, xUnit.

**Spec:** The December 4 user request and `docs/superpowers/specs/2026-11-30-auther-native-winui3-design.md`. The referenced PDF was unavailable for this review. Reconcile its requirements when supplied.

## Global Constraints

- Use normalized 0–1000 coordinates per display. Preserve display identity through rendering and input.
- Preserve VoiceAuto, ConfirmEvery and TutorOnly policy decisions on all entry points.
- Keep xUnit tests independent of live Win32, OCR and audio. Build the app with VS MSBuild on x64.
- The checkout has existing uncommitted implementation changes. Review and stage only task-owned hunks.

## Review Focus

- A long note immediately followed by an append retains both bodies (task 1).
- A closed window or rejected dispatcher request cannot acknowledge an unwritten note (task 1).
- A missing label in a group of annotations cannot produce a mark at the origin (task 2).
- A cursor crossing monitors during OCR cannot redirect a mark or click (tasks 2 and 3).
- A missing named control or rejected native input cannot report a successful click (task 3).

## Task 1 — Show the complete note on the first visible frame

**Files and interfaces.** Replace the fire-and-forget NotepadCommand event in `src/Auther.Core/OneBrain/DesktopToolExecutor.cs` with an awaitable handler `Func<string,string,string,bool,Task>?` (action, title, markdown, append). Wire it in `src/Auther.App/App.xaml.cs`. Replace the incremental writer in `src/Auther.App/Windows/InkNotepadWindow.xaml.cs` with `void ApplyNote(string title, string markdown, bool append)`. Update the OCR-to-note caller in the same window. Cover dispatch in `tests/Auther.Tests/ReviewFixesTests.cs`.

- [ ] Add executor tests with a gated fake handler. For open-with-content assert `Assert.False(resultTask.IsCompleted)` until the handler applies it, then assert success. For a faulted or absent handler assert failure. Send two sequential writes and assert the second is an append with its original body.
- [ ] Run `dotnet test tests/Auther.Tests/Auther.Tests.csproj --filter FullyQualifiedName~ReviewFixesTests`. Expect the acknowledgement tests to fail before the change.
- [ ] Apply the title and complete editor text in one dispatcher callback before first activation. For append, join the current editable text and new nonempty body with two newlines. Preserve manual edits, plain open, close and explicit replace. Treat a fresh close/reopen as a new window. Complete the handler after applying the change, and fault it on callback failure or enqueue rejection. Keep cursor and sound effects independent of text delivery.
- [ ] Exercise literal note commands without a model and generated lessons through the existing teach path. Keep open-with-content a single tool call when content is known. For a lesson, show the outline immediately and apply subsequent generated sections as they arrive. Avoid reactivating an already-visible note on each append so the target app can retain focus.
- [ ] Rerun the filtered tests. On Windows open a 4,000-character note, append immediately, edit manually, append again, then close and reopen. Verify the first visible frame has text and the final content matches character for character. The old four-character/16 ms loop schedules roughly 16 seconds of waits for that first body alone.
- [ ] Commit the verified hunks as `fix: apply note content when the window opens`.

## Task 2 — Resolve and render drawing targets once per step

**Files and interfaces.** `src/Auther.Core/OneBrain/DesktopToolExecutor.cs` owns step execution. `src/Auther.Platform/WindowsScreenReaderService.cs` already exposes `MatchQueryInSnapshot(ScreenReadingSnapshot snap, string query)` returning `NormalizedRect?`. Reuse that algorithm through the contracts layer if required by project references. Keep `src/Auther.App/Windows/DrawingOverlayWindow.xaml.cs` as the rendering endpoint. Add executor coverage in `tests/Auther.Tests/ReviewFixesTests.cs`.

- [ ] With a counting fake reader, test two named highlights in one step, an unmatched label, clear-only, and two narrated steps. Assert one read per step containing labels, zero for clear-only, and zero published marks for an unresolved group. Simulate the active monitor changing after capture and assert every resolved mark uses the snapshot device.
- [ ] Run the task 1 filtered command. Expect the one-read and missing-label assertions to fail.
- [ ] In ExecuteDrawAsync resolve each group before publishing. Read one snapshot lazily at its first text anchor, match all names against that snapshot and use its display. Return the missing label in the tool failure. Keep explicit coordinates, shape sizes, step order, narration and clear behavior. Fetch UIA controls lazily only for items that use point snapping. Discard observations between steps.
- [ ] Rerun filtered tests. On mixed-DPI monitors draw a circle by coordinates, highlight two visible labels and clear. Check placement against the actual controls and confirm an underlying app can still receive a click through the overlay.
- [ ] Commit as `fix: resolve drawing anchors from one screen observation`.

## Task 3 — Click only a resolved target and report delivery failures

**Files and interfaces.** `src/Auther.Core/OneBrain/DesktopToolExecutor.cs` owns ExecuteClickAsync. `src/Auther.Platform/Win32InputService.cs` retains `void ClickAt(NormalizedPoint norm, DisplayInfo display, string button)` and propagates native delivery errors. `src/Auther.Core/OneBrain/OneBrainSession.cs` owns instant-command feedback and tool descriptions. Add tests to `tests/Auther.Tests/ReviewFixesTests.cs`.

- [ ] Test missing name, incomplete coordinate pair, a valid coordinate pair including zero, UIA hit, OCR-only hit and native input exception. Assert no input for unresolved requests, exactly one click for valid requests, zero OCR reads on a UIA hit, and failure feedback on a thrown input error. With different initial and OCR displays assert the OCR click uses the snapshot display.
- [ ] Run the filtered tests and confirm the current missing-name path clicks (500,500).
- [ ] Make an explicit name authoritative. Try UIA then one fresh OCR snapshot using task 2's matcher. On a miss return a failure without flashing or injecting input. For coordinate-only requests require two finite numbers and retain existing clamping and snapping. Carry the resolved display into both feedback and input.
- [ ] Check SetCursorPos and the inserted event count for each native click operation. Propagate failure without retrying partially delivered clicks. Publish success feedback only after input delivery and preserve the post-action foreground report. Ensure the instant router surfaces the executor failure.
- [ ] Run the full suite with `dotnet test tests/Auther.Tests/Auther.Tests.csproj`. Build with `& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" src/Auther.App/Auther.App.csproj -p:Platform=x64`. Expect green tests and a successful build.
- [ ] In Windows Calculator, click a named digit and verify the display changes once. Repeat with a missing name, an overlay visible, and a secondary monitor. Confirm TutorOnly and declined approval produce no input. Record median and slowest elapsed time over ten identical before/after runs for opening the long note, drawing two labels and clicking a named control. Time to visible text, marks or app response is the endpoint.
- [ ] Commit as `fix: reject unresolved clicks and surface input failures`.
