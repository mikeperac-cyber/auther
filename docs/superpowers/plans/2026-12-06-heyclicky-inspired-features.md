# HeyClicky-Inspired Features Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make Auther teach on the real screen and offer work proactively, the way HeyClicky does, by joining up pieces Auther already has.

**Architecture:** Most features extend existing seams rather than adding systems: the guide tools (`guide_task` / `report_guide_step`), the speech-paced `draw_program`, `ScreenDrawingOverlay` mark state, `suggest_followups`, `VoiceCatalog`/`AudioConfig`, `AppPreferences`, `RoutineScheduler`/`AutonomousJobRunner`, and the settings `UserControl` sections. Pure decision logic goes in small static classes with xUnit tests; WinUI glue is verified by building with VS MSBuild and a hands-on check.

**Tech Stack:** .NET 10, WinUI 3, xUnit, NAudio, SQLite (`standing_memory` key/value table).

**Spec:** The HeyClicky walkthrough of 2026-12-06 (summarised in "What we saw" below). There is no separate design doc; rulings made from it are provisional and go in the ledger.

## What we saw (the spec)

1. **Click-to-advance guide:** a dashed box + "Click 7" label on the real control; it waits for the user's click, re-looks, then highlights the next control; each step is a chat bubble.
2. **Speak-and-draw board:** a separate grid-paper window it draws on while speaking, step by step, and it also marks the real screen (circled 56 on Calculator). The board stays open.
3. **Word-by-word captions:** caption at the bottom of the screen, words lit as spoken; optional setting.
4. **On-screen follow-up chips:** suggestions appear next to the content, not only in the chat; "Clear" dismisses them.
5. **Voice picker:** voices with personality labels, speed presets, output device, test sound.
6. **Handwritten note card:** note text written out in a handwriting font.
7. **Daily suggestion cards:** "N ideas for today" from recent activity; each card has why + plan on hover and Do it / Adjust / Nah; some repeat daily.
8. **Ready-to-start agents:** named, reusable agents in a carousel with Start now.
9. **Step-by-step chat bubbles:** a reply is shown as short bubbles, answer first.
10. **In-panel settings:** settings open inside the panel with a sidebar.
11. **Agent autonomy settings:** toggles for suggesting tasks and announcing jobs by voice.

## Global Constraints

- `dotnet test tests/Auther.Tests/Auther.Tests.csproj --blame-hang-timeout 90s` stays green; tests never touch live Win32, OCR, audio or the network.
- App project builds with `"C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" src/Auther.App/Auther.App.csproj -p:Platform=x64`.
- Screen geometry exchanged with the model is normalized 0–1000 per display; marks carry `DisplayName`.
- Screen/clipboard/tool text sent to the model stays wrapped by `OneBrainSession.WrapUntrusted`.
- Anything that starts work ("Do it", "Start now", guide auto-advance) goes through the current `SafetyMode`; nothing here auto-approves a gated tool.
- New `AppPreferences`/`AudioConfig` fields get defaults so saved JSON without them still loads.
- Compact C#, file-scoped namespaces; keep CRLF line endings in existing files.

## Review Focus

1. A click that misses the guide target, lands on another monitor, or arrives while a turn is running must not advance the guide or start a second turn (Task 1 tests).
2. The model's suggestion JSON is missing, fenced, truncated or has more than 3 items: show what parses (max 3), never crash, and don't regenerate more than once per hour after a failure (Task 7 tests).
3. The user closes the board window while a drawing program is still playing: the remaining board steps reopen a board instead of throwing (Task 2 test).
4. Reply text with decimals ("2.5"), "e.g.", URLs, numbered lists or code fences must not be split mid-thought into bubbles (Task 6 tests).
5. A follow-up anchor computed from marks near the screen edge must stay on screen (Task 4 tests).

## Not doing (and why)

- HeyClicky's "always approve file uploads" and "show updates beside the cursor" toggles: Auther has no upload flow or cursor progress feed to switch.
- Voice personalities: `VoiceCatalog` already carries a subtitle per voice; Task 5 only adds what's missing.
- A drawing thumbnail in chat history: an activity row "Drew …" is added instead (Task 2).

---

### Task 1: Click-to-advance guide

**Files:**
- Modify: `src/Auther.Contracts/DrawingContracts.cs` (add `ScreenClick`, add `Clicked` to `IScreenScrollFollower`)
- Modify: `src/Auther.Platform/WindowsScrollFollower.cs` (raise `Clicked` on `WM_LBUTTONUP` = `0x0202`)
- Create: `src/Auther.Core/OneBrain/GuideClickMatcher.cs`
- Modify: `src/Auther.Core/OneBrain/DesktopToolExecutor.cs:587-648` (shared target drawing; event carries display)
- Modify: `src/Auther.Core/OneBrain/OneBrainSession.cs:48-49,113-130` (store target display; `OnUserClickAsync`)
- Modify: `src/Auther.App/App.xaml.cs` (subscribe `ScrollFollower.Clicked` → `OneBrain.OnUserClickAsync`)
- Test: `tests/Auther.Tests/GuideFlowTests.cs`

**Interfaces:**
- Produces: `public readonly record struct ScreenClick(int X, int Y, DateTimeOffset At);` and `event EventHandler<ScreenClick>? Clicked;` on `IScreenScrollFollower`.
- Produces: `public static class GuideClickMatcher { public static bool IsHit(ScreenClick click, NormalizedPoint target, DisplayInfo display, int radiusPx = 48); }` — false when the click is outside `display`'s pixel rect.
- Produces: `public event EventHandler<(GuideStep Step, DisplayInfo Display)>? GuideTargetShown;` on `DesktopToolExecutor`, raised by `ShowGuideTarget` with `Step.Target` replaced by the UIA-snapped point. `GuideTaskRequested` and `GuideStepReported` keep their signatures.
- Produces: `public DisplayInfo? ActiveGuideDisplay { get; private set; }` on `OneBrainSession`, set (with `ActiveGuideStep`) from `GuideTargetShown`; cleared on `GoalComplete`.
- Produces: `public Task<bool> OnUserClickAsync(ProviderProfile profile, ScreenClick click, CancellationToken ct = default)` on `OneBrainSession` — returns true when it started a guide turn.

- [ ] **Step 1: Write the failing tests**

```csharp
// Display(x, y, w, h): test helper returning a DisplayInfo named "D1" with ScaleFactor 1.
[Fact] public void IsHit_InsideRadius_True()
    => Assert.True(GuideClickMatcher.IsHit(new(960, 540, default), new(500, 500), Display(0, 0, 1920, 1080)));
[Fact] public void IsHit_OutsideRadius_False()
    => Assert.False(GuideClickMatcher.IsHit(new(960 + 60, 540, default), new(500, 500), Display(0, 0, 1920, 1080)));
[Fact] public void IsHit_OtherMonitor_False()
    => Assert.False(GuideClickMatcher.IsHit(new(2880, 540, default), new(500, 500), Display(0, 0, 1920, 1080)));

[Fact] public async Task OnUserClick_OnTarget_RunsOneGuideTurn()
// Scripted SSE: turn 1 calls guide_task {goal:"7x8", first_step:{instruction:"Click 7", target:{x:500,y:500}}};
// turn 2 replies "ok". After AskAsync, OnUserClickAsync(click at target) returns true and the
// second request body's last user message contains "[guide] The user clicked the target for: Click 7".
[Fact] public async Task OnUserClick_Miss_DoesNothing()      // returns false; no second request
[Fact] public async Task OnUserClick_WhileTurnActive_Ignored() // OnChatRequest blocks turn 1; click returns false
[Fact] public async Task ReportGuideStep_DrawsNextTarget()   // report_guide_step {status:"done", next_step:{instruction:"Click ×", target:{x:700,y:500}}} → FakeOverlay shows a mark labelled "Click ×"
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Auther.Tests/Auther.Tests.csproj --filter GuideFlowTests`
Expected: FAIL — `GuideClickMatcher` / `OnUserClickAsync` not defined.

- [ ] **Step 3: Implement**
  - `GuideClickMatcher.IsHit`: reject clicks outside the display's pixel rect; convert target with `CoordinateMath` and compare distance to `radiusPx * display.ScaleFactor`.
  - Extract `private void ShowGuideTarget(GuideStep step, DisplayInfo display)` from `ExecuteGuideTask`; draw a dashed `Box` (W/H 60 normalized units around the snapped point) labelled `step.TargetLabel ?? step.Instruction`, plus the cursor fly-to. Call it from `ExecuteReportGuideStep` when `next_step` has a target.
  - `OnUserClickAsync`: return false when no active guide, `IsTurnActive`, or `!IsHit`; otherwise call `AskAsync(profile, $"[guide] The user clicked the target for: {step.Instruction}. Look at the screen and call report_guide_step.")`. Debounce: ignore clicks within 400 ms of the last accepted one.
  - `WindowsScrollFollower`: on `WM_LBUTTONUP` raise `Clicked` with `info.pt`. Update every `IScreenScrollFollower` fake in tests.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/Auther.Tests/Auther.Tests.csproj`
Expected: PASS, whole suite.

- [ ] **Step 5: Commit** — `feat: guide advances when the user clicks the highlighted target`

### Task 2: Speak-and-draw board

**Files:**
- Modify: `src/Auther.Contracts/DrawingContracts.cs` (add `public enum DrawSurface { Screen, Board }`, `DrawElement.Surface` default `Screen`)
- Modify: `src/Auther.Core/OneBrain/DesktopToolExecutor.cs:298-337` (route elements by surface; parse `"surface"` and top-level `"board_title"`)
- Modify: `src/Auther.Core/OneBrain/OneBrainSession.cs` (`draw_on_screen` tool description: board usage)
- Create: `src/Auther.App/Shell/MarkRenderer.cs` (mark-drawing loop moved out of `DrawingOverlayWindow.RenderMarks`)
- Create: `src/Auther.App/Windows/BoardWindow.xaml(.cs)` (grid-paper canvas; own `ScreenDrawingOverlay`; caption strip)
- Modify: `src/Auther.App/Windows/DrawingOverlayWindow.xaml.cs:120+` (call `MarkRenderer`)
- Modify: `src/Auther.App/App.xaml.cs` (set `ToolExecutor.OpenBoard`)
- Test: `tests/Auther.Tests/BoardRoutingTests.cs`

**Interfaces:**
- Produces: `public Func<string, IOverlayCanvas>? OpenBoard { get; set; }` on `DesktopToolExecutor`; the returned canvas is reused until `IsBoardOpen` is false.
- Produces: `public Func<bool>? IsBoardOpen { get; set; }` on `DesktopToolExecutor`.
- Produces: `internal static class MarkRenderer { public static void Render(Canvas canvas, IReadOnlyList<TrackedOverlayMark> marks, Func<DrawElement, (double X, double Y, double W, double H)> dipRect, double opacityScale = 1); }`
- Board coordinates: 0–1000 across the board's canvas, not a display.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task DrawProgram_BoardElements_GoToBoard_ScreenElementsToOverlay()
// steps: [{say:"7 rows", elements:[{kind:"text", surface:"board", x:100,y:100,label:"7 rows of 8"}]},
//         {say:"like your calculator", elements:[{kind:"circle", x:500,y:200}]}], board_title:"multiplication"
// Assert: OpenBoard called once with "multiplication"; FakeBoard got 1 element; FakeOverlay got 1 circle.
[Fact] public async Task DrawProgram_BoardClosedMidProgram_ReopensBoard()
// IsBoardOpen returns false after step 1 → OpenBoard called twice; result Success.
[Fact] public async Task DrawProgram_BoardElements_NoOpenBoard_FailsWithMessage()
// OpenBoard null → Success false, Output contains "board".
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/Auther.Tests/Auther.Tests.csproj --filter BoardRoutingTests`
Expected: FAIL — `DrawSurface` / `OpenBoard` not defined.

- [ ] **Step 3: Implement routing in the executor, then the window**
  - Executor: split each step's visible elements by `Surface`; board elements skip display binding.
  - `MarkRenderer`: move the per-mark loop from `RenderMarks` unchanged; the overlay passes `ScreenPenMath.DisplayDipRect`-based rects, the board passes its canvas size.
  - `BoardWindow`: 720×480 DIP, grid paper (light dot grid via `DotGridHelper`), title bar text = board title, normal close button; holds `new ScreenDrawingOverlay(capture, new NullScrollFollower(), foley)` (a private no-op `IScreenScrollFollower` in `BoardWindow.xaml.cs`; board marks don't follow scrolling) and renders on `CompositionTarget.Rendering` like the overlay. Caption strip at the bottom mirrors `SetLiveCaption`.
  - After a program that drew on a board, add notch activity row `"Drew {board_title}"`.

- [ ] **Step 4: Run tests and build**

Run: `dotnet test tests/Auther.Tests/Auther.Tests.csproj` then the VS MSBuild command.
Expected: PASS; build succeeded.

- [ ] **Step 5: Hands-on check** — ask "show me 7 groups of 8 with a calculator open": a board opens and draws step by step while speaking, and a mark appears on the real Calculator. Close the board mid-way: no crash.

- [ ] **Step 6: Commit** — `feat: draw_program can draw on a grid-paper board window`

### Task 3: Word-by-word captions

**Files:**
- Modify: `src/Auther.Contracts/SafetyAndProfiles.cs:183` (`public bool CaptionsEnabled { get; init; } = false;` on `AppPreferences`)
- Create: `src/Auther.Core/OneBrain/CaptionWordTimer.cs`
- Modify: `src/Auther.Core/OneBrain/OneBrainSession.cs:~205-212` (raise `SentenceSpeaking` before each `_audio.SpeakAsync`)
- Modify: `src/Auther.App/App.xaml.cs` (when `Preferences.CaptionsEnabled`, `Overlay.SetLiveCaption(sentence)`; clear when speech ends)
- Modify: `src/Auther.App/Windows/DrawingOverlayWindow.xaml(.cs)` (caption as two `Run`s: spoken bright `#F5F5F7`, upcoming dim `#8E8E93`)
- Test: `tests/Auther.Tests/CaptionWordTimerTests.cs`

**Interfaces:**
- Produces: `public static class CaptionWordTimer { public static int WordsSpokenAt(string text, TimeSpan elapsed, double speechRate); }` — words per second = `2.6 * speechRate`; result clamped to `[0, wordCount]`.
- Produces: `public event EventHandler<string>? SentenceSpeaking;` on `OneBrainSession`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void WordsSpokenAt_Start_IsZero() => Assert.Equal(0, CaptionWordTimer.WordsSpokenAt("one two three", TimeSpan.Zero, 1.0));
[Fact] public void WordsSpokenAt_OneSecond_AtRate1_IsTwo() => Assert.Equal(2, CaptionWordTimer.WordsSpokenAt("a b c d e", TimeSpan.FromSeconds(1), 1.0));
[Fact] public void WordsSpokenAt_Long_ClampsToWordCount() => Assert.Equal(3, CaptionWordTimer.WordsSpokenAt("a b c", TimeSpan.FromMinutes(1), 1.0));
[Fact] public void AppPreferences_OldJson_CaptionsOff()
    => Assert.False(JsonSerializer.Deserialize<AppPreferences>("{\"ExcludeFromCapture\":true}")!.CaptionsEnabled);
```

- [ ] **Step 2: Run to verify they fail** — `--filter CaptionWordTimerTests`; Expected: FAIL, type not defined.
- [ ] **Step 3: Implement** the timer (floor of `elapsed.TotalSeconds * 2.6 * rate`), the event, and the overlay `Run` split driven by a 50 ms `DispatcherQueueTimer` while a caption is shown.
- [ ] **Step 4: Run tests and build** — Expected: PASS; build succeeded.
- [ ] **Step 5: Commit** — `feat: optional word-by-word captions while Auther speaks`

### Task 4: On-screen follow-up chips

**Files:**
- Create: `src/Auther.Core/OneBrain/FollowupPlacement.cs`
- Create: `src/Auther.App/Windows/FollowupChipsWindow.xaml(.cs)` (borderless, topmost, no-activate row of chips + "Clear")
- Modify: `src/Auther.App/App.xaml.cs:291-295` (place chips by the last marks when there are any; otherwise keep notch chips)
- Test: `tests/Auther.Tests/FollowupPlacementTests.cs`

**Interfaces:**
- Produces: `public static class FollowupPlacement { public static NormalizedPoint? Anchor(IReadOnlyList<DrawElement> marks, string displayName); }` — below the bounding box of `marks` on that display (+30 units), x = box centre, clamped to `[80, 920]` × `[40, 940]`; `null` when no marks on that display.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Anchor_NoMarks_Null() => Assert.Null(FollowupPlacement.Anchor([], "D1"));
[Fact] public void Anchor_BelowBox() // box x 400..600, y 200..300 → (500, 330)
[Fact] public void Anchor_NearBottomEdge_Clamped() // box ending at y 990 → y == 940
[Fact] public void Anchor_IgnoresOtherDisplay() // only marks on "D2" → null for "D1"
```

- [ ] **Step 2: Run to verify they fail** — `--filter FollowupPlacementTests`; Expected: FAIL.
- [ ] **Step 3: Implement** `Anchor` (box from X/Y/W/H and Points), then the window: clicking a chip closes the window and runs `OneBrain.AskAsync` with the chip text through the notch's normal ask path; "Clear" and Escape close it; it also closes on the next user turn.
- [ ] **Step 4: Run tests and build** — Expected: PASS; build succeeded.
- [ ] **Step 5: Commit** — `feat: follow-up chips appear next to what Auther drew`

### Task 5: Voice settings — speed presets, output device, captions toggle

**Files:**
- Modify: `src/Auther.Contracts/SafetyAndProfiles.cs:159` (`public int OutputDeviceIndex { get; init; } = -1;` — `-1` is the Windows default device)
- Modify: `src/Auther.Platform/WasapiAudioService.cs:810,863` (`DeviceNumber = config.OutputDeviceIndex`)
- Modify: `src/Auther.App/Windows/Settings/VoiceSection.xaml(.cs)` (preset buttons 0.75× / 1× / 1.25× / 1.5× next to the slider; output device combo listing `WaveOut.GetCapabilities(i)`; "Captions while Auther talks" toggle bound to `AppPreferences.CaptionsEnabled`; "Play a test sound" → `Audio.PlayChime("suggestion")`)
- Test: `tests/Auther.Tests/ContractsAndPlatformTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
[Fact] public void AudioConfig_OldJson_UsesDefaultOutputDevice()
    => Assert.Equal(-1, JsonSerializer.Deserialize<AudioConfig>("{\"SpeechRate\":1.0}")!.OutputDeviceIndex);
```

- [ ] **Step 2: Run to verify it fails** — Expected: FAIL, no `OutputDeviceIndex`.
- [ ] **Step 3: Implement** the field, the two `WaveOutEvent` uses, and the settings UI. Preset buttons set the existing slider value (75–145 range stays).
- [ ] **Step 4: Run tests and build** — Expected: PASS; build succeeded.
- [ ] **Step 5: Hands-on check** — pick a preset, change device, play test sound, toggle captions and hear a reply with captions.
- [ ] **Step 6: Commit** — `feat: voice speed presets, output device and captions toggle`

### Task 6: Step-by-step reply bubbles

**Files:**
- Create: `src/Auther.Core/OneBrain/ReplyChunker.cs`
- Modify: `src/Auther.App/Windows/ArcNotchWindow.xaml.cs:~700-720` (at turn end, replace the streamed bubble with one bubble per chunk)
- Test: `tests/Auther.Tests/ReplyChunkerTests.cs`

**Interfaces:**
- Produces: `public static class ReplyChunker { public static IReadOnlyList<string> Split(string reply, int maxChunks = 8); }` — splits on sentence ends (`. ! ?` followed by space + capital/digit) and on blank lines; numbered/bulleted list items are one chunk each; fenced code blocks stay whole; extra sentences merge into the last chunk.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Split_Sentences() => Assert.Equal(["The answer is 56.", "Start with 7."], ReplyChunker.Split("The answer is 56. Start with 7."));
[Fact] public void Split_KeepsDecimal() => Assert.Single(ReplyChunker.Split("Pi is about 3.14 here."));
[Fact] public void Split_KeepsEg() => Assert.Single(ReplyChunker.Split("Use a tool, e.g. Calculator, for this."));
[Fact] public void Split_KeepsUrl() => Assert.Single(ReplyChunker.Split("See https://example.com/a.b for more."));
[Fact] public void Split_ListItems() => Assert.Equal(3, ReplyChunker.Split("Steps:\n1. Press 7\n2. Press ×").Count);
[Fact] public void Split_CodeFenceWhole() => Assert.Contains(ReplyChunker.Split("Run:\n```\na. b. c.\n```"), c => c.Contains("a. b. c."));
[Fact] public void Split_CapsChunks() => Assert.Equal(8, ReplyChunker.Split(string.Join(" ", Enumerable.Repeat("Go.", 20))).Count);
```

- [ ] **Step 2: Run to verify they fail** — `--filter ReplyChunkerTests`; Expected: FAIL.
- [ ] **Step 3: Implement** `Split`, then the notch swap (only when the reply has 2+ chunks; Copy / Read aloud / Save to note keep using the full reply text).
- [ ] **Step 4: Run tests and build** — Expected: PASS; build succeeded.
- [ ] **Step 5: Commit** — `feat: show replies as short step bubbles`

### Task 7: Daily suggestion cards

**Files:**
- Modify: `src/Auther.Contracts/ToolsAndAgents.cs` (add `public sealed record TaskSuggestion(string Id, string Title, string Why, string Plan, bool Daily);`)
- Modify: `src/Auther.Contracts/SafetyAndProfiles.cs:183` (`public bool SuggestTasks { get; init; } = true;`)
- Modify: `src/Auther.Core/Storage/AutherDatabase.cs` (`AppendRecentPrompt(string)`, `LoadRecentPrompts()` — memory key `recent:prompts`, newest 30, each truncated to 200 chars)
- Modify: `src/Auther.Core/OneBrain/OneBrainSession.cs:229` (`AskAsync` records the raw user prompt via `AppendRecentPrompt`, skipping `[guide]` prompts)
- Create: `src/Auther.Agents/TaskSuggestionService.cs`
- Modify: `src/Auther.App/Windows/ArcNotchWindow.xaml(.cs)` (home: "N ideas for today" card; hover shows Why + Plan; Do it / Adjust / Nah)
- Test: `tests/Auther.Tests/TaskSuggestionTests.cs`

**Interfaces:**
- Produces: `public sealed class TaskSuggestionService(UniversalLlmRouter llm, AutherDatabase db)` with
  - `public static IReadOnlyList<TaskSuggestion> Parse(string modelText)` — accepts a JSON array or `{ "ideas": [...] }`, strips code fences, max 3, drops items without title or plan.
  - `public static bool ShouldGenerate(bool enabled, DateOnly today, string? cachedDay, DateTimeOffset? lastFailureAt, DateTimeOffset now)` — false when disabled, already cached for today, or a failure happened within the last hour.
  - `public Task<IReadOnlyList<TaskSuggestion>> GetTodayAsync(ProviderProfile profile, bool enabled, CancellationToken ct = default)` — caches under `suggestions:{yyyy-MM-dd}`, records failures under `suggestions:lastFailure`, filters ids in `suggestions:dismissed`.
  - `public void Dismiss(string id)`.
- Consumes: `AutonomousJobRunner.StartJobAsync(profile, title, goal, safetyMode)` for Do it; `RoutineScheduler.CreateRoutine(name, goal, "daily")` when `Daily`.
- Prompt: system text asks for up to 3 jobs the user would plausibly want done today, based only on the recent prompts (wrapped with `WrapUntrusted("recent_prompts", …)`), each with title, why, plan, daily.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Parse_FencedArray() // "```json\n[{...},{...}]\n```" → 2
[Fact] public void Parse_IdeasObject_CapsAt3() // 5 ideas → 3
[Fact] public void Parse_Garbage_Empty() => Assert.Empty(TaskSuggestionService.Parse("sorry, I can't"));
[Fact] public void Parse_DropsItemWithoutPlan()
[Fact] public void ShouldGenerate_CachedToday_False()
[Fact] public void ShouldGenerate_FailedTenMinutesAgo_False()
[Fact] public void ShouldGenerate_Disabled_False()
[Fact] public async Task GetToday_UsesCacheOnSecondCall() // reuse ScriptedSseHandler from AgentsAndRoutinesTests: one chat request across two calls
[Fact] public async Task GetToday_FiltersDismissed()
[Fact] public void RecentPrompts_KeepsNewest30_Truncated()
```

- [ ] **Step 2: Run to verify they fail** — `--filter TaskSuggestionTests`; Expected: FAIL.
- [ ] **Step 3: Implement** the service and storage, then the notch home card: Do it → `StartJobAsync` with the current safety mode (and `CreateRoutine` if `Daily`), Adjust → put the plan in the ask box, Nah → `Dismiss`. Generate only when the panel opens, never on a timer.
- [ ] **Step 4: Run tests and build** — Expected: PASS; build succeeded.
- [ ] **Step 5: Hands-on check** with a reachable model: open the panel, see up to 3 cards, hover one, press Nah and see it gone after reopening.
- [ ] **Step 6: Commit** — `feat: daily suggestion cards with do it / adjust / nah`

### Task 8: Ready-to-start agents

**Files:**
- Modify: `src/Auther.Contracts/ToolsAndAgents.cs` (add `public sealed record AgentTemplate(string Id, string Name, string Blurb, string Goal);`)
- Modify: `src/Auther.Core/Storage/AutherDatabase.cs` (`SaveAgentTemplate`, `LoadAgentTemplates`, `DeleteAgentTemplate` — memory keys `template:{id}`)
- Modify: `src/Auther.App/Windows/WorkShelfWindow.xaml(.cs)` (horizontal "Ready to start" carousel: name, blurb, Start now, Remove; "Save as agent" on finished jobs)
- Modify: `src/Auther.App/Windows/ArcNotchWindow.xaml.cs` (Do it on a suggestion also saves an `AgentTemplate`)
- Test: `tests/Auther.Tests/AgentsAndRoutinesTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
[Fact] public void AgentTemplates_RoundTripAndDelete()
// save two, load → 2 ordered by Name; delete one → 1.
```

- [ ] **Step 2: Run to verify it fails** — Expected: FAIL, methods missing.
- [ ] **Step 3: Implement** storage, then the carousel (Start now → `StartJobAsync(profile, Name, Goal, SafetyMode)`).
- [ ] **Step 4: Run tests and build** — Expected: PASS; build succeeded.
- [ ] **Step 5: Commit** — `feat: reusable ready-to-start agents in the Work Shelf`

### Task 9: Handwritten note writing

**Files:**
- Modify: `src/Auther.Contracts/SafetyAndProfiles.cs:183` (`public bool NoteHandwriting { get; init; } = true;`)
- Create: `src/Auther.Core/OneBrain/NoteRevealPlan.cs`
- Modify: `src/Auther.App/Windows/InkNotepadWindow.xaml(.cs)` (when Auther writes, reveal the new text over time; "Aa" button toggles `Ink Free` font, saved to preferences)
- Test: `tests/Auther.Tests/NoteRevealPlanTests.cs`

**Interfaces:**
- Produces: `public static class NoteRevealPlan { public static IReadOnlyList<int> Steps(int newChars, int frameMs = 30, int maxMs = 1800); }` — cumulative character counts per frame, ending at `newChars`; at most `maxMs / frameMs` frames; empty when `newChars == 0`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Steps_EndsAtTotal() => Assert.Equal(50, NoteRevealPlan.Steps(50)[^1]);
[Fact] public void Steps_LongTextCapped() => Assert.True(NoteRevealPlan.Steps(4000).Count <= 60);
[Fact] public void Steps_Zero_Empty() => Assert.Empty(NoteRevealPlan.Steps(0));
[Fact] public void Steps_Increasing() // strictly increasing
```

- [ ] **Step 2: Run to verify they fail** — Expected: FAIL.
- [ ] **Step 3: Implement**; in `ApplyNote`, set the final text immediately for the word count and selection (keeps the `0 words` fix), then animate the visible prefix with a `DispatcherQueueTimer`; typing by the user cancels the animation and shows the full text.
- [ ] **Step 4: Run tests and build** — Expected: PASS; build succeeded.
- [ ] **Step 5: Hands-on check** — "note one two three" writes out over about a second in Ink Free; a 4,000-character note finishes within 1.8 s.
- [ ] **Step 6: Commit** — `feat: notes write themselves out in a handwriting font`

### Task 10: Settings inside the panel

**Files:**
- Modify: `src/Auther.App/Windows/SettingsWindow.xaml.cs:17` (make `SectionCatalog` `internal static`)
- Modify: `src/Auther.App/Windows/ArcNotchWindow.xaml(.cs)` (gear swaps the panel body for a sidebar + `ContentPresenter` hosting `SectionCatalog[i].Factory(app)`; panel grows to 720×520 DIP while in settings; back arrow returns)
- No new tests (UI only).

- [ ] **Step 1: Implement**; sections are created lazily and cached per panel session; the settings window stays reachable from the tray menu.
- [ ] **Step 2: Build** — Expected: build succeeded; `dotnet test` still green.
- [ ] **Step 3: Hands-on check** — open each section from the panel; changes persist after restart.
- [ ] **Step 4: Commit** — `feat: open settings inside the notch panel`

### Task 11: Agent autonomy settings

**Files:**
- Modify: `src/Auther.Contracts/SafetyAndProfiles.cs:183` (`public bool AnnounceJobs { get; init; } = true;`)
- Modify: `src/Auther.App/Windows/Settings/AgentsSection.xaml(.cs)` (toggles: "Suggest tasks every day" → `SuggestTasks`; "Speak when a job starts or finishes" → `AnnounceJobs`)
- Modify: `src/Auther.App/Windows/ArcNotchWindow.xaml.cs:738-744`, `src/Auther.App/Windows/WorkShelfWindow.xaml.cs:348-354` (speak only when `AnnounceJobs`)
- Test: `tests/Auther.Tests/ContractsAndPlatformTests.cs`

- [ ] **Step 1: Write the failing test**

```csharp
[Fact] public void AppPreferences_OldJson_AutonomyDefaults()
{ var p = JsonSerializer.Deserialize<AppPreferences>("{}")!; Assert.True(p.SuggestTasks); Assert.True(p.AnnounceJobs); }
```

- [ ] **Step 2: Run to verify it fails** — Expected: FAIL, no `AnnounceJobs`.
- [ ] **Step 3: Implement** the field, the toggles and the two gates.
- [ ] **Step 4: Run tests and build** — Expected: PASS; build succeeded.
- [ ] **Step 5: Commit** — `feat: agent settings for daily suggestions and job announcements`

## Order and dependencies

- Tasks 1, 2, 3, 6, 9 are independent of each other.
- Task 4 reads the overlay's marks; do it after Task 2 so board marks are excluded (they have `Surface = Board`).
- Task 5 surfaces Task 3's `CaptionsEnabled`; do it after Task 3.
- Task 8 depends on Task 7 (Do it saves a template). Task 11 depends on Task 7 (`SuggestTasks`).
- Task 10 is last among UI tasks so it hosts the sections Tasks 5 and 11 changed.

## Results

(Filled in during execution.)
