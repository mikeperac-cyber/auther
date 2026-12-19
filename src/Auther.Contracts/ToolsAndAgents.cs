namespace Auther.Contracts;

public sealed record UiaElementInfo(
    string Name,
    string ControlType,
    string AutomationId,
    NormalizedRect Bounds,
    bool IsEnabled,
    bool IsFocusable);

public sealed record ForegroundSignature(
    nint WindowHandle,
    string WindowTitle,
    string ProcessName,
    string FocusedControlName);

public sealed record ScreenTextLine(
    string Text,
    NormalizedRect Bounds);

public sealed record ScreenReadingSnapshot(
    ForegroundSignature Foreground,
    string FullText,
    IReadOnlyList<ScreenTextLine> Lines,
    DisplayInfo Display,
    DateTimeOffset CapturedAt);

public sealed record ScreenContextPayload(
    string ScreenshotJpegBase64,
    int ImageWidth,
    int ImageHeight,
    DisplayInfo Display,
    NormalizedPoint CursorNorm,
    ForegroundSignature Foreground,
    IReadOnlyList<UiaElementInfo> InteractiveControls);

public sealed record ToolCallRequest(
    string CallId,
    string ToolName,
    string ArgumentsJson,
    string Source = "voice");

public sealed record ToolExecutionResult(
    string CallId,
    string ToolName,
    bool Success,
    string Output,
    bool WasBlockedBySafety = false,
    bool PendingApproval = false,
    string? ApprovalId = null);

public sealed record ApprovalRequest(
    string Id,
    string ToolName,
    string Summary,
    string ArgumentsJson,
    string? JobId = null,
    bool IsDestructive = false,
    bool IsExternalSend = false,
    DateTimeOffset CreatedAt = default);

public enum ApprovalDecisionKind
{
    Approve,
    ApproveWithEditedArgs,
    Cancel
}

public sealed record ApprovalDecision(
    string ApprovalId,
    ApprovalDecisionKind Kind,
    string? EditedArgumentsJson = null);

public sealed record SpawnAgentRequestInfo(
    string Goal,
    string? ParentJobId);

/// <summary>A job Auther suggests for today, from the user's recent prompts.</summary>
public sealed record TaskSuggestion(string Id, string Title, string Why, string Plan, bool Daily);

/// <summary>A named, reusable background agent the user can start again from the Work Shelf.</summary>
public sealed record AgentTemplate(string Id, string Name, string Blurb, string Goal);

public sealed record GuideStep(
    string Instruction,
    NormalizedPoint? Target = null,
    string? TargetLabel = null);

public enum GuideStepStatus
{
    Done,
    NotYet,
    GoalComplete,
    Stuck
}

public sealed record GuideStepReport(
    GuideStepStatus Status,
    string? Feedback = null,
    GuideStep? NextStep = null);

public enum AgentJobStatus
{
    Queued,
    Running,
    WaitingForApproval,
    Completed,
    Failed,
    Cancelled
}

public sealed record AgentPlanStep(
    string Title,
    string Status);

public sealed record AgentCitation(
    string Label,
    string Target);

public sealed record AgentJobSnapshot(
    string JobId,
    string Title,
    string Goal,
    AgentJobStatus Status,
    string WorkspacePath,
    IReadOnlyList<AgentPlanStep> Plan,
    string? Summary,
    IReadOnlyList<string> OutputFiles,
    IReadOnlyList<AgentCitation> Citations,
    string? PendingApprovalId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    /// <summary>Serialized agent conversation checkpoint used to durably resume multi-round jobs after approval.</summary>
    string? ConversationStateJson = null,
    /// <summary>spawn_agent recursion depth (0 = user/routine-initiated). Capped to prevent unbounded agent spawning.</summary>
    int SpawnDepth = 0);

public sealed record AgentRoutine(
    string RoutineId,
    string Name,
    string GoalPrompt,
    string Cadence,
    int IntervalMinutes,
    string? TimeOfDay,
    bool Enabled,
    DateTimeOffset? LastRunAt,
    DateTimeOffset NextRunAt);

public static class CanonicalTools
{
    public const string DrawOnScreen = "draw_on_screen";
    public const string ManageNotepad = "manage_notepad";
    public const string OpenOrFocusApp = "open_or_focus_app";
    public const string ClickUiElement = "click_ui_element";
    public const string TypeTextOrHotkey = "type_text_or_hotkey";
    public const string SwitchScreenOrWindow = "switch_screen_or_window";
    public const string DragAndDrop = "drag_and_drop";
    public const string GoogleSearch = "google_search";
    public const string CreateWindowsShortcut = "create_windows_shortcut";
    public const string CreateFilesOrCode = "create_files_or_code";
    public const string GuideTask = "guide_task";
    public const string ReportGuideStep = "report_guide_step";
    public const string Show3DExplainer = "show_3d_explainer";
    public const string SpawnAgent = "spawn_agent";
    public const string BrowserAction = "browser_action";
    public const string McpCall = "mcp_call";
    public const string ReadScreenText = "read_screen_text";
    public const string UpdatePlan = "update_plan";
    public const string SuggestFollowups = "suggest_followups";
    public const string PinCursor = "pin_cursor";
    public const string ScrollScreen = "scroll_screen";
    public const string SystemWait = "system_wait";

    public static readonly IReadOnlySet<string> ReadOnlyOrOverlayTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        DrawOnScreen,
        ManageNotepad,
        GuideTask,
        ReportGuideStep,
        UpdatePlan,
        SuggestFollowups,
        PinCursor,
        Show3DExplainer,
        ReadScreenText,
        SystemWait
    };

    public static readonly IReadOnlySet<string> DestructiveOrExternalTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        CreateFilesOrCode,
        CreateWindowsShortcut,
        McpCall,
        BrowserAction
    };

    /// <summary>
    /// Mutating tools Voice Auto may run without approval (file creation is still gated to Auther's job
    /// workspaces). Anything not read-only, not in this set and not MCP/browser requires approval, so a
    /// newly added tool is never auto-allowed by omission.
    /// </summary>
    public static readonly IReadOnlySet<string> VoiceAutoTools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ClickUiElement,
        TypeTextOrHotkey,
        DragAndDrop,
        OpenOrFocusApp,
        SwitchScreenOrWindow,
        GoogleSearch,
        ScrollScreen,
        SpawnAgent,
        CreateFilesOrCode,
        // CreateWindowsShortcut is intentionally not here: writing a .url into the Desktop/Start Menu from
        // untrusted input needs explicit user approval (VoiceAuto already gates unknown tools).
    };
}
