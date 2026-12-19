# Auther voice-act + review-fix implementation plan

**Goal:** make "speak → understand → act → answer" work with local and cloud models, and land the review fixes.
**Architecture:** keep the existing WinUI 3 / Core / Agents split; add small, testable helpers in Core, wire them from App.
**Branch:** `codex/responsive-desktop-actions` (existing branch with working changes).

## Global constraints

- No new NuGet dependencies; keep C# compact/file-scoped style.
- `dotnet test tests/Auther.Tests/Auther.Tests.csproj -p:Platform=x64` must stay green.
- App build requires VS MSBuild x64.
- Do not commit yet; leave changes in the working tree.

## Tasks

### Task 1 — Voice can act with local models (`Auther.Core`, `Auther.App`)

Files: `src/Auther.Core/Llm/UniversalLlmRouter.cs`, `src/Auther.App/App.xaml.cs`, `tests/Auther.Tests/LlmAndSafetyTests.cs` (or new test file).

- `UniversalLlmRouter.WithPromptToolInstructions(messages, toolsJson)` → appends a system instruction that teaches the already-parsed `<tool_call>{"name":..,"arguments":{..}}</tool_call>` protocol when the model has no native `tools` capability. `StreamChatAsync` uses it when `profile.SupportsNativeTools && !CompactPromptMode && caps.SupportsTools == false`.
- `AutoDiscoverLocalServerAsync` must not prefer `qwen2.5vl:7b` (vision only, no tools). Pick with `PickBestOllamaModel` (qwen3.5:4b first) when the current model cannot call tools. Keep a tools-capable user selection.
- `OllamaServerLauncher` (Core or Platform helper) auto-starts an installed `ollama serve` when the active local Ollama profile is unreachable, waits for `/api/tags` and logs the outcome so voice can act after a cold start.

Tests: prompt-tool instructions injected & contain protocol + tool names; native-tool models do not get the injection; model pick prefers a tools-capable listed model.

### Task 2 — 3D Studio crash (`Auther.App`)

Root-cause the live crash on opening `Studio3DWindow` via the `✦ 3D Engine` chip (instrument `RenderDaVinciViewport` first, reproduce, then fix for real). Keep an automated/manual smoke path and document it.

### Task 3 — Voice approvals resume (`Auther.Core`, `Auther.Agents`, `Auther.App`)

- `OneBrainSession` stores a pause state when a round ends `PendingApproval`; new `ResumeAfterApprovalAsync(ApprovalRequest pending, ToolExecutionResult result, ct)` continues the ReAct rounds from the next round after the approved/cancelled tool observation.
- `AutonomousJobRunner.ResolveApprovalAsync` for `JobId == null` calls the resume path after executing the tool (or for cancel, resumes with a cancelled observation).
- `AutonomousJobRunner.ApprovalResolved` event; notch clears its inline approval card when Work Shelf/another surface resolves the same id.

Tests: fakes proving the approved tool runs once, observation reaches history, a follow-up model round streams, and cancel doesn't execute the tool.

### Task 4 — MCP + browser honesty (`Auther.Core`, `Auther.App`)

- Inject connected MCP tools into the model prompt as untrusted data (`Mcp.ToolSummary` / provider hook), refresh tools at startup in the background.
- `InvokeToolAsync` refuses disabled servers; JSON-RPC error / `result.isError == true` are failures.
- Settings: Connect validates (`RefreshToolsAsync`) before showing Connected and shows errors; count reflects rendered items.
- `browser_action` schema/prompt only advertises implemented operations (`tabs`, `open`, `snapshot`, `extract`, `screenshot`).

Tests: MCP error detection helper, disabled refusal (or helper tests), schema operation list.

### Task 5 — Safety (`Auther.Core`)

- `create_windows_shortcut` no longer auto-allowed in VoiceAuto (approval required); keep validation.
- `SafetyPath.TryResolveContained` resolves an existing file symlink leaf so it cannot escape the Jobs root. Tests for both plus existing behaviour.

### Task 6 — Docs + UI polish (`README.md`, `ARCHITECTURE.md`, `Auther.App`)

- Truth pass: CPU XAML 3D, GDI capture, NAudio WinMM, 22 tools, 90 MCP-capable of 128, Alt+Space = talk, warm OCR loop, test count.
- Auto-collapse respects prompt focus/text; capture-yield includes Board & FollowupChips; tooltip/Shortcuts text corrected; cursor swatch reflects saved colour; Orbit slider sync.

### Task 7 — Verification

- Full `dotnet test` x64, MSBuild App, live launch + 3D chip + local Ollama turn (tools), review diff.
