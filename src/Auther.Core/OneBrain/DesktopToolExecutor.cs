using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using Auther.Contracts;
using Auther.Core.Safety;
using Auther.Core.Storage;
using Auther.Drawing3D;
using Auther.Platform;

namespace Auther.Core.OneBrain;

/// <summary>
/// Executes all canonical OS-native, drawing, 3D, MCP, and browser tools under SafetyPolicyEngine,
/// applying 40-unit UIA control snapping for pointer/circle/click coordinates.
/// </summary>
public sealed class DesktopToolExecutor
{
    private readonly IScreenCaptureService _capture;
    private readonly IUiaService _uia;
    private readonly IInputService _input;
    private readonly IOverlayCanvas _overlay;
    private readonly DaVinciStudioRenderer _studio3D;
    private readonly SafetyPolicyEngine _safety;
    private readonly IMcpClientManager _mcp;
    private readonly IBrowserBridge _browser;
    private readonly AutherDatabase _db;
    private readonly IScreenReaderService? _screenReader;

    public event EventHandler<ApprovalRequest>? ApprovalRequested;
    public Func<string, string, string, bool, Task>? NotepadCommand { get; set; }
    /// <summary>Display the model observed this turn; coordinate actions target it even if the cursor has since moved.</summary>
    public DisplayInfo? TurnDisplay { get; set; }
    /// <summary>Directories create_files_or_code may write to without prior approval (defaults to Auther's job workspaces).</summary>
    public IReadOnlyList<string> AllowedWriteRoots { get; set; } = [SafetyPath.DefaultJobsRoot];
    public event EventHandler<Scene3D>? Scene3DRequested;
    public event EventHandler<SpawnAgentRequestInfo>? SpawnAgentRequested;
    public event EventHandler<(NormalizedPoint Target, string Label, DisplayInfo Display)>? CursorActionRequested;
    public event EventHandler<(string Goal, GuideStep Step)>? GuideTaskRequested;
    public event EventHandler<GuideStepReport>? GuideStepReported;
    /// <summary>A guide target was highlighted; Step.Target is the UIA-snapped point on Display.</summary>
    public event EventHandler<(GuideStep Step, DisplayInfo Display)>? GuideTargetShown;
    public event EventHandler<IReadOnlyList<string>>? FollowupsRequested;
    public event EventHandler<(NormalizedPoint Target, string Label, int HoldMs, DisplayInfo Display)>? PinCursorRequested;

    public DesktopToolExecutor(
        IScreenCaptureService capture,
        IUiaService uia,
        IInputService input,
        IOverlayCanvas overlay,
        DaVinciStudioRenderer studio3D,
        SafetyPolicyEngine safety,
        IMcpClientManager mcp,
        IBrowserBridge browser,
        AutherDatabase db,
        IScreenReaderService? screenReader = null)
    {
        _capture = capture;
        _uia = uia;
        _input = input;
        _overlay = overlay;
        _studio3D = studio3D;
        _safety = safety;
        _mcp = mcp;
        _browser = browser;
        _db = db;
        _screenReader = screenReader;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(
        ToolCallRequest request,
        SafetyMode mode,
        bool preApproved = false,
        string? jobId = null,
        CancellationToken ct = default)
    {
        if (!preApproved)
        {
            var eval = _safety.Evaluate(mode, request, _mcp);
            if (eval.Outcome == SafetyGateOutcome.BlockTutorOnly)
            {
                return new ToolExecutionResult(request.CallId, request.ToolName, false, eval.Reason, WasBlockedBySafety: true);
            }
            if (eval.Outcome == SafetyGateOutcome.RequireApproval)
            {
                var approval = new ApprovalRequest(
                    Id: Guid.NewGuid().ToString("N")[..10],
                    ToolName: request.ToolName,
                    Summary: eval.Reason,
                    ArgumentsJson: request.ArgumentsJson,
                    JobId: jobId,
                    IsDestructive: eval.IsDestructive,
                    IsExternalSend: eval.IsExternalSend,
                    CreatedAt: DateTimeOffset.UtcNow);
                _db.SavePendingApproval(approval);
                ApprovalRequested?.Invoke(this, approval);
                return new ToolExecutionResult(
                    request.CallId,
                    request.ToolName,
                    false,
                    $"Awaiting user approval ({approval.Id}): {eval.Reason}",
                    PendingApproval: true,
                    ApprovalId: approval.Id);
            }
        }

        return request.ToolName.ToLowerInvariant() switch
        {
            CanonicalTools.DrawOnScreen => await ExecuteDrawAsync(request, ct),
            CanonicalTools.ClickUiElement => await ExecuteClickAsync(request, ct),
            CanonicalTools.TypeTextOrHotkey => ExecuteTypeOrHotkey(request),
            CanonicalTools.DragAndDrop => ExecuteDrag(request),
            CanonicalTools.OpenOrFocusApp => ExecuteOpenApp(request),
            CanonicalTools.SwitchScreenOrWindow => ExecuteSwitchWindow(request),
            CanonicalTools.ManageNotepad => await ExecuteNotepadAsync(request),
            CanonicalTools.GoogleSearch => ExecuteGoogleSearch(request),
            CanonicalTools.CreateFilesOrCode => ExecuteCreateFiles(request, preApproved),
            CanonicalTools.CreateWindowsShortcut => ExecuteCreateShortcut(request),
            CanonicalTools.Show3DExplainer => ExecuteShow3D(request),
            CanonicalTools.SpawnAgent => ExecuteSpawnAgent(request, jobId),
            CanonicalTools.McpCall => await ExecuteMcpAsync(request, ct),
            CanonicalTools.BrowserAction => await ExecuteBrowserAsync(request, ct),
            CanonicalTools.ReadScreenText => await ExecuteReadScreenAsync(request, ct),
            CanonicalTools.GuideTask => ExecuteGuideTask(request),
            CanonicalTools.ReportGuideStep => ExecuteReportGuideStep(request),
            CanonicalTools.UpdatePlan => new ToolExecutionResult(request.CallId, request.ToolName, true,
                "Plan updates are handled by the running job's plan tracker."),
            CanonicalTools.SuggestFollowups => ExecuteSuggestFollowups(request),
            CanonicalTools.PinCursor => ExecutePinCursor(request),
            CanonicalTools.ScrollScreen => ExecuteScroll(request),
            CanonicalTools.SystemWait => await ExecuteWaitAsync(request, ct),
            _ => new ToolExecutionResult(request.CallId, request.ToolName, false, $"Unknown tool '{request.ToolName}'.")
        };
    }

    private async Task<ToolExecutionResult> ExecuteReadScreenAsync(ToolCallRequest req, CancellationToken ct)
    {
        if (_screenReader is null)
            return new ToolExecutionResult(req.CallId, req.ToolName, false, "Screen OCR reader is not attached.");

        var snap = await _screenReader.ReadScreenAsync(ct);
        string? query = null;
        if (!string.IsNullOrWhiteSpace(req.ArgumentsJson))
        {
            try
            {
                // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
                if (doc.RootElement.TryGetProperty("query", out var q)) query = q.GetString();
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var match = snap.Lines.FirstOrDefault(l => l.Text.Contains(query, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                _overlay.ShowElements(
                [
                    new DrawElement
                    {
                        Kind = DrawElementKind.Highlight,
                        X = match.Bounds.X,
                        Y = match.Bounds.Y,
                        W = Math.Max(40, match.Bounds.W),
                        H = Math.Max(22, match.Bounds.H),
                        Color = "#F5A623",
                        Label = query,
                        DisplayName = snap.Display.DeviceName
                    }
                ], $"Found \"{query}\" on screen");
                CursorActionRequested?.Invoke(this, (match.Bounds.Center, $"Found: {query}", snap.Display));
                return new ToolExecutionResult(req.CallId, req.ToolName, true,
                    $"Found \"{match.Text}\" at ({match.Bounds.Center.X:F0},{match.Bounds.Center.Y:F0}) [rect {match.Bounds.X:F0},{match.Bounds.Y:F0},{match.Bounds.W:F0}x{match.Bounds.H:F0}].");
            }
            return new ToolExecutionResult(req.CallId, req.ToolName, false, $"Could not find \"{query}\" in {snap.Lines.Count} OCR lines on screen.");
        }

        var linesSummary = string.Join("\n", snap.Lines.Take(45).Select(l =>
            $"[{(int)l.Bounds.Center.X},{(int)l.Bounds.Center.Y}] {l.Text}"));
        var header = $"Window: {snap.Foreground.ProcessName} — \"{snap.Foreground.WindowTitle}\" ({snap.Lines.Count} lines)";
        return new ToolExecutionResult(req.CallId, req.ToolName, true, string.IsNullOrWhiteSpace(linesSummary) ? $"{header}\n(No text detected)" : $"{header}\n{linesSummary}");
    }

    /// <summary>Speaks one narration line during a draw program (wired to OneBrain TTS by the host).</summary>
    public Func<string, Task>? SpeakLineAsync { get; set; }
    /// <summary>Opens (or re-opens) the grid-paper board window with a title; set by the host.</summary>
    public Func<string, IOverlayCanvas>? OpenBoard { get; set; }
    /// <summary>False once the user has closed the board, so the next board mark opens a new one.</summary>
    public Func<bool>? IsBoardOpen { get; set; }
    /// <summary>Raised with the board title after a drawing put marks on the board.</summary>
    public event EventHandler<string>? BoardDrawn;
    private IOverlayCanvas? _board;

    private async Task<ToolExecutionResult> ExecuteDrawAsync(ToolCallRequest req, CancellationToken ct)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        string? caption = doc.RootElement.TryGetProperty("caption", out var cap) ? cap.GetString() : null;
        var boardTitle = doc.RootElement.TryGetProperty("board_title", out var bt) ? bt.GetString() ?? "Board" : "Board";
        var drewOnBoard = false;

        // Sends board marks to the board window (opening it if needed) and returns the screen marks.
        List<DrawElement>? RouteToBoard(List<DrawElement> visible, string? stepCaption)
        {
            var board = visible.Where(e => e.Surface == DrawSurface.Board).ToList();
            if (board.Count == 0) return visible;
            if (OpenBoard is null) return null;
            if (_board is null || IsBoardOpen?.Invoke() == false) _board = OpenBoard(boardTitle);
            _board.AppendElements(board, stepCaption);
            drewOnBoard = true;
            return visible.Where(e => e.Surface != DrawSurface.Board).ToList();
        }
        const string noBoard = "draw_on_screen: board marks need the board window, which isn't available here.";

        async Task<(List<DrawElement> Elements, string? Error)> ParseElements(JsonElement arr)
        {
            var elements = new List<DrawElement>();
            ScreenReadingSnapshot? snapshot = null;
            IReadOnlyList<UiaElementInfo>? controls = null;
            var needsPointSnap = new List<bool>();

            foreach (var item in arr.EnumerateArray())
            {
                var onBoard = item.TryGetProperty("surface", out var sf) && sf.ValueKind == JsonValueKind.String
                    && sf.GetString()!.Equals("board", StringComparison.OrdinalIgnoreCase);
                var typeStr = item.TryGetProperty("type", out var t) ? (t.GetString() ?? "pointer").ToLowerInvariant() : "pointer";
                var kind = typeStr switch
                {
                    "box" => DrawElementKind.Box,
                    "rect" => DrawElementKind.Box,
                    "arrow" => DrawElementKind.Arrow,
                    "circle" => DrawElementKind.Circle,
                    "clear" => DrawElementKind.Clear,
                    "highlight" => DrawElementKind.Wash,
                    "wash" => DrawElementKind.Wash,
                    "text" => DrawElementKind.Text,
                    "label" => DrawElementKind.Text,
                    "num" => DrawElementKind.NumberBubble,
                    "number" => DrawElementKind.NumberBubble,
                    "step" => DrawElementKind.NumberBubble,
                    "underline" => DrawElementKind.Underline,
                    "spotlight" => DrawElementKind.Spotlight,
                    _ => DrawElementKind.Pointer
                };

                var x = ReadDouble(item, "x");
                var y = ReadDouble(item, "y");
                var w = ReadDouble(item, "w", 100);
                var h = ReadDouble(item, "h", 60);
                var targetText = item.TryGetProperty("target_text", out var tt) && tt.ValueKind == JsonValueKind.String
                    ? tt.GetString()?.Trim()
                    : null;
                string? elementDisplayName = null;

                if (!onBoard && !string.IsNullOrWhiteSpace(targetText))
                {
                    if (_screenReader is null)
                        return ([], $"draw_on_screen could not resolve label '{targetText}' because screen reading is unavailable.");

                    snapshot ??= await _screenReader.ReadFreshScreenAsync(ct);
                    var foundRect = WindowsScreenReaderService.MatchQueryInSnapshot(snapshot, targetText);
                    if (foundRect is not { } r)
                        return ([], $"draw_on_screen could not find label '{targetText}' in the current screen observation.");

                    elementDisplayName = snapshot.Display.DeviceName;
                    if (kind is DrawElementKind.Box or DrawElementKind.Wash or DrawElementKind.Highlight or DrawElementKind.Spotlight)
                    {
                        x = r.X;
                        y = r.Y;
                        w = Math.Max(36, r.W);
                        h = Math.Max(22, r.H);
                    }
                    else
                    {
                        x = r.Center.X;
                        y = r.Center.Y;
                    }
                }

                elements.Add(new DrawElement
                {
                    Kind = kind,
                    X = CoordinateMath.ClampNorm(x),
                    Y = CoordinateMath.ClampNorm(y),
                    W = CoordinateMath.ClampNorm(w),
                    H = CoordinateMath.ClampNorm(h),
                    FromX = CoordinateMath.ClampNorm(ReadDouble(item, "from_x")),
                    FromY = CoordinateMath.ClampNorm(ReadDouble(item, "from_y")),
                    ToX = CoordinateMath.ClampNorm(ReadDouble(item, "to_x")),
                    ToY = CoordinateMath.ClampNorm(ReadDouble(item, "to_y")),
                    Radius = ReadDouble(item, "radius", 28),
                    Label = item.TryGetProperty("text", out var tx) ? tx.GetString()
                        : item.TryGetProperty("label", out var l) ? l.GetString() : null,
                    Color = item.TryGetProperty("color", out var c) ? c.GetString() ?? "#2563EB" : "#2563EB",
                    FontSize = ReadDouble(item, "font_size", 22),
                    DisplayName = elementDisplayName,
                    Surface = onBoard ? DrawSurface.Board : DrawSurface.Screen
                });
                needsPointSnap.Add(string.IsNullOrWhiteSpace(targetText)
                    && kind is (DrawElementKind.Pointer or DrawElementKind.Circle or DrawElementKind.NumberBubble));
            }

            if (elements.Any(el => el.Kind != DrawElementKind.Clear && el.DisplayName is null && el.Surface == DrawSurface.Screen))
            {
                // Bind every coordinate-based mark and its optional UIA snap to the same display as
                // this group's OCR anchors. Deferring this until all labels are resolved keeps the
                // result independent of whether coordinate elements occur before or after labels.
                var groupDisplay = snapshot?.Display ?? ActionDisplay();
                for (var i = 0; i < elements.Count; i++)
                {
                    var element = elements[i];
                    if (element.Kind == DrawElementKind.Clear || element.DisplayName is not null || element.Surface == DrawSurface.Board) continue;

                    if (needsPointSnap[i])
                    {
                        controls ??= _uia.GetInteractiveControls(groupDisplay);
                        var snapped = UiaSnapper.SnapPoint(new NormalizedPoint(element.X, element.Y), controls);
                        element = element with { X = snapped.Point.X, Y = snapped.Point.Y };
                    }

                    elements[i] = element with { DisplayName = groupDisplay.DeviceName };
                }
            }

            return (elements, null);
        }

        // HeyClicky-style drawing program: ordered steps of { say, caption, elements, delay_ms }
        // played with speech pacing; ink accumulates across steps.
        if (doc.RootElement.TryGetProperty("steps", out var stepsEl) && stepsEl.ValueKind == JsonValueKind.Array)
        {
            var played = 0;
            foreach (var step in stepsEl.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                var say = step.TryGetProperty("say", out var sy) ? sy.GetString() : null;
                var stepCaption = step.TryGetProperty("caption", out var sc) ? sc.GetString() : caption;
                var (stepElements, parseError) = step.TryGetProperty("elements", out var se) && se.ValueKind == JsonValueKind.Array
                    ? await ParseElements(se)
                    : ([], null);

                if (parseError is not null)
                    return new ToolExecutionResult(req.CallId, req.ToolName, false, parseError);

                if (stepElements.Any(el => el.Kind == DrawElementKind.Clear))
                    _overlay.Clear();

                var visibleElements = RouteToBoard(stepElements.Where(el => el.Kind != DrawElementKind.Clear).ToList(), stepCaption);
                if (visibleElements is null)
                    return new ToolExecutionResult(req.CallId, req.ToolName, false, noBoard);
                if (visibleElements.Count > 0)
                    _overlay.AppendElements(visibleElements, stepCaption);
                else if (stepCaption is not null)
                    _overlay.SetLiveCaption(stepCaption);

                if (!string.IsNullOrWhiteSpace(say) && SpeakLineAsync is not null)
                {
                    try { await SpeakLineAsync(say.Trim()); } catch { }
                }

                var delayMs = (int)Math.Clamp(ReadDouble(step, "delay_ms", 0), 0, 5000);
                if (delayMs > 0) await Task.Delay(delayMs, ct);
                played++;
            }

            if (played == 0)
                return new ToolExecutionResult(req.CallId, req.ToolName, false, "draw program had no steps.");
            if (drewOnBoard) BoardDrawn?.Invoke(this, boardTitle);
            return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Played {played}-step drawing program.");
        }

        var (elements, error) = doc.RootElement.TryGetProperty("elements", out var arr) && arr.ValueKind == JsonValueKind.Array
            ? await ParseElements(arr)
            : ([], null);
        if (error is not null)
            return new ToolExecutionResult(req.CallId, req.ToolName, false, error);

        var screenElements = RouteToBoard(elements, caption);
        if (screenElements is null)
            return new ToolExecutionResult(req.CallId, req.ToolName, false, noBoard);
        if (screenElements.Count > 0 || !drewOnBoard) _overlay.ShowElements(screenElements, caption);
        if (drewOnBoard) BoardDrawn?.Invoke(this, boardTitle);
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Rendered {elements.Count} pen-stroke element(s).");
    }

    private async Task<ToolExecutionResult> ExecuteClickAsync(ToolCallRequest req, CancellationToken ct)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var root = doc.RootElement;
        var button = root.TryGetProperty("button", out var b) ? b.GetString() ?? "left" : "left";

        NormalizedPoint target;
        DisplayInfo display;
        var resolvedVia = "coords";
        if (root.TryGetProperty("target_name", out var tn))
        {
            if (tn.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(tn.GetString()))
                return new ToolExecutionResult(req.CallId, req.ToolName, false,
                    "A named click requires a non-empty target_name. The named target is authoritative; provide coordinates only when you intend a coordinate click.");

            var queryName = tn.GetString()!.Trim();
            display = ActionDisplay();
            IReadOnlyList<UiaElementInfo> controls;
            try { controls = _uia.GetInteractiveControls(display); }
            catch { controls = []; }

            if (UiaSnapper.TryFindUniqueControlByName(queryName, controls, out var found) && found is not null)
            {
                target = found.Bounds.Center;
                resolvedVia = "uia";
            }
            else if (_screenReader is not null)
            {
                ScreenReadingSnapshot snapshot;
                try { snapshot = await _screenReader.ReadFreshScreenAsync(ct); }
                catch (Exception ex)
                {
                    return new ToolExecutionResult(req.CallId, req.ToolName, false,
                        $"Could not read the screen to resolve target '{queryName}': {ex.Message}");
                }

                if (!WindowsScreenReaderService.TryMatchUniqueQueryInSnapshot(snapshot, queryName, out var ocrRect))
                    return new ToolExecutionResult(req.CallId, req.ToolName, false,
                        $"Could not uniquely resolve named click target '{queryName}' to one whole OCR line in the current screen observation.");

                target = ocrRect.Center;
                display = snapshot.Display;
                resolvedVia = "ocr";
            }
            else
            {
                return new ToolExecutionResult(req.CallId, req.ToolName, false,
                    $"Could not find named click target '{queryName}': UI Automation did not match it and screen OCR is unavailable.");
            }
        }
        else
        {
            if (!TryReadFiniteCoordinate(root, "x", out var x) || !TryReadFiniteCoordinate(root, "y", out var y))
                return new ToolExecutionResult(req.CallId, req.ToolName, false,
                    "A coordinate click requires both x and y as finite numbers in the normalized 0–1000 range.");

            display = ActionDisplay();
            var raw = NormalizedPoint.Clamped(x, y);
            IReadOnlyList<UiaElementInfo> controls;
            try { controls = _uia.GetInteractiveControls(display); }
            catch { controls = []; }
            target = UiaSnapper.SnapPoint(raw, controls).Point;
        }

        try { _input.ClickAt(target, display, button); }
        catch (Exception ex)
        {
            return new ToolExecutionResult(req.CallId, req.ToolName, false,
                $"Click delivery failed at ({target.X:F0}, {target.Y:F0}) [{button}, via {resolvedVia}]: {ex.Message}");
        }

        // Success feedback only follows confirmed native input delivery.
        _overlay.FlashClickTarget(target, button, display);
        CursorActionRequested?.Invoke(this, (target, $"Clicked ({target.X:F0}, {target.Y:F0})", display));
        return new ToolExecutionResult(req.CallId, req.ToolName, true,
            $"Clicked ({target.X:F0}, {target.Y:F0}) [{button}, via {resolvedVia}]. {PostActionState()}");
    }

    private ToolExecutionResult ExecuteTypeOrHotkey(ToolCallRequest req)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var hasText = doc.RootElement.TryGetProperty("text", out var t) && !string.IsNullOrEmpty(t.GetString());
        var hasKeys = doc.RootElement.TryGetProperty("keys", out var k) &&
            k.ValueKind == JsonValueKind.Array && k.EnumerateArray().Any(e => !string.IsNullOrEmpty(e.GetString()));
        if (hasText && hasKeys)
            return new ToolExecutionResult(req.CallId, req.ToolName, false,
                "type_text_or_hotkey accepts EITHER 'text' OR 'keys', not both — a hotkey after typing would submit a half-typed field. Retry with one.");
        if (!hasText && !hasKeys)
            return new ToolExecutionResult(req.CallId, req.ToolName, false,
                "type_text_or_hotkey requires at least one of 'text' or 'keys'.");

        var did = hasText ? "typed text" : "sent hotkey";
        try
        {
            if (hasText)
                _input.TypeText(t.GetString()!);
            else
            {
                var keys = k.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => s.Length > 0).ToList();
                var unknown = keys.Where(key => Win32InputService.MapKeyToVk(key) == 0).ToList();
                if (unknown.Count > 0)
                    return new ToolExecutionResult(req.CallId, req.ToolName, false,
                        $"Unknown hotkey key(s): {string.Join(", ", unknown)}. Nothing was sent.");
                _input.SendHotkeys(keys);
            }
        }
        catch (Exception ex)
        {
            return new ToolExecutionResult(req.CallId, req.ToolName, false, $"Input delivery failed ({did}): {ex.Message}");
        }
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Dispatched: {did}. {PostActionState()}");
    }

    private ToolExecutionResult ExecuteDrag(ToolCallRequest req)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var root = doc.RootElement;
        if (!TryReadFiniteCoordinate(root, "from_x", out var fx) || !TryReadFiniteCoordinate(root, "from_y", out var fy) ||
            !TryReadFiniteCoordinate(root, "to_x", out var tx) || !TryReadFiniteCoordinate(root, "to_y", out var ty))
            return new ToolExecutionResult(req.CallId, req.ToolName, false,
                "drag_and_drop requires from_x, from_y, to_x and to_y as finite numbers in the normalized 0–1000 range.");

        var display = ActionDisplay();
        try { _input.DragAndDrop(NormalizedPoint.Clamped(fx, fy), NormalizedPoint.Clamped(tx, ty), display); }
        catch (Exception ex)
        {
            return new ToolExecutionResult(req.CallId, req.ToolName, false, $"Drag delivery failed: {ex.Message}");
        }
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Drag completed. {PostActionState()}");
    }

    private ToolExecutionResult ExecuteOpenApp(ToolCallRequest req)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var app = doc.RootElement.TryGetProperty("app_name", out var a) ? a.GetString() ?? string.Empty : string.Empty;
        var ok = _input.OpenOrFocusApp(app);
        return new ToolExecutionResult(req.CallId, req.ToolName, ok,
            ok ? $"Opened/focused '{app}'. {PostActionState()}" : $"Failed to open '{app}'.");
    }

    private ToolExecutionResult ExecuteSwitchWindow(ToolCallRequest req)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var mode = doc.RootElement.TryGetProperty("mode", out var m) ? m.GetString() ?? string.Empty : string.Empty;
        var target = doc.RootElement.TryGetProperty("target", out var t) ? t.GetString() : null;
        var ok = _input.SwitchWindow(mode, target);
        return new ToolExecutionResult(req.CallId, req.ToolName, ok, ok ? $"Switched ({mode})." : "Switch failed.");
    }

    private async Task<ToolExecutionResult> ExecuteNotepadAsync(ToolCallRequest req)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var action = doc.RootElement.TryGetProperty("action", out var a) ? a.GetString() ?? "open" : "open";
        // Empty title = keep the note's current title.
        var title = doc.RootElement.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
        var noteName = string.IsNullOrWhiteSpace(title) ? "Ink Note" : title;
        var md = doc.RootElement.TryGetProperty("markdown_content", out var m) ? m.GetString() ?? string.Empty : string.Empty;
        var append = (doc.RootElement.TryGetProperty("append", out var ap) && ap.ValueKind == JsonValueKind.True)
            || action.Equals("append", StringComparison.OrdinalIgnoreCase);
        var handler = NotepadCommand;
        if (handler is null)
            return new ToolExecutionResult(req.CallId, req.ToolName, false,
                "Ink Note could not be updated because its window handler is not connected.");

        try
        {
            await handler(action, title, md, append);
            return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Ink Note '{noteName}' ({action}).");
        }
        catch (Exception ex)
        {
            return new ToolExecutionResult(req.CallId, req.ToolName, false,
                $"Ink Note '{noteName}' ({action}) failed: {ex.Message}");
        }
    }

    private ToolExecutionResult ExecuteGoogleSearch(ToolCallRequest req)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var query = doc.RootElement.TryGetProperty("query", out var q) ? q.GetString() ?? string.Empty : string.Empty;
        var wantsChrome = !doc.RootElement.TryGetProperty("open_in_chrome", out var oc)
            || oc.ValueKind != JsonValueKind.False;
        var url = "https://www.google.com/search?q=" + Uri.EscapeDataString(query);
        if (wantsChrome && TryLaunchChrome(url))
            return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Opened Chrome search for '{query}'.");
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return new ToolExecutionResult(req.CallId, req.ToolName, true,
            wantsChrome
                ? $"Opened search for '{query}' in the default browser (Chrome not found)."
                : $"Opened search for '{query}'.");
    }

    /// <summary>Locates chrome.exe via App Paths registry and standard install dirs, then launches it with the URL.</summary>
    private static bool TryLaunchChrome(string url)
    {
        foreach (var candidate in ChromeCandidates())
        {
            try
            {
                if (File.Exists(candidate))
                {
                    Process.Start(new ProcessStartInfo(candidate, $"\"{url}\"") { UseShellExecute = false });
                    return true;
                }
            }
            catch { }
        }
        return false;
    }

    private static IEnumerable<string> ChromeCandidates()
    {
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        })
        {
            if (!string.IsNullOrWhiteSpace(root))
                yield return Path.Combine(root, @"Google\Chrome\Application\chrome.exe");
        }
        var appPaths = ReadChromeAppPath(Registry.LocalMachine)
            ?? ReadChromeAppPath(Registry.CurrentUser);
        if (!string.IsNullOrWhiteSpace(appPaths))
            yield return appPaths;
    }

    private static string? ReadChromeAppPath(RegistryKey hive)
    {
        try
        {
            using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe");
            return key?.GetValue(null) as string;
        }
        catch { return null; }
    }

    private ToolExecutionResult ExecuteGuideTask(ToolCallRequest req)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var root = doc.RootElement;
        var goal = root.TryGetProperty("goal", out var g) ? g.GetString() ?? string.Empty : string.Empty;
        var step = ParseGuideStep(root.TryGetProperty("first_step", out var fs) ? fs : default);
        if (step is null)
            return new ToolExecutionResult(req.CallId, req.ToolName, false, "guide_task requires { goal, first_step: { instruction } }.");

        GuideTaskRequested?.Invoke(this, (goal, step));

        if (step.Target is not null) ShowGuideTarget(step, ActionDisplay());

        return new ToolExecutionResult(req.CallId, req.ToolName, true,
            $"Guiding toward \"{goal}\". Current step: {step.Instruction}");
    }

    /// <summary>Boxes the step's target (snapped to the nearest UIA control) and flies the cursor there.</summary>
    private void ShowGuideTarget(GuideStep step, DisplayInfo display)
    {
        if (step.Target is not { } target) return;
        var snapped = UiaSnapper.SnapPoint(target, _uia.GetInteractiveControls(display)).Point;
        var label = step.TargetLabel ?? step.Instruction;
        // shortcut: solid box — the overlay renderer has no dash style yet.
        _overlay.ShowElements(
        [
            new DrawElement
            {
                Kind = DrawElementKind.Box,
                X = CoordinateMath.ClampNorm(snapped.X - 30),
                Y = CoordinateMath.ClampNorm(snapped.Y - 30),
                W = 60,
                H = 60,
                Color = "#F5A623",
                Label = label,
                DisplayName = display.DeviceName
            }
        ], step.Instruction);
        CursorActionRequested?.Invoke(this, (snapped, label, display));
        GuideTargetShown?.Invoke(this, (step with { Target = snapped }, display));
    }

    private ToolExecutionResult ExecuteReportGuideStep(ToolCallRequest req)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var root = doc.RootElement;
        var statusStr = root.TryGetProperty("status", out var s) ? s.GetString() ?? "not_yet" : "not_yet";
        var status = statusStr.ToLowerInvariant() switch
        {
            "done" => GuideStepStatus.Done,
            "goal_complete" => GuideStepStatus.GoalComplete,
            "stuck" => GuideStepStatus.Stuck,
            _ => GuideStepStatus.NotYet
        };
        var feedback = root.TryGetProperty("feedback", out var f) ? f.GetString() : null;
        var nextStep = root.TryGetProperty("next_step", out var ns) ? ParseGuideStep(ns) : null;
        var report = new GuideStepReport(status, feedback, nextStep);
        GuideStepReported?.Invoke(this, report);
        if (nextStep?.Target is not null && status is GuideStepStatus.Done or GuideStepStatus.NotYet)
            ShowGuideTarget(nextStep, ActionDisplay());
        var msg = status switch
        {
            GuideStepStatus.GoalComplete => $"Guide complete.{(feedback is null ? "" : $" {feedback}")}",
            GuideStepStatus.Stuck => $"Marked stuck.{(feedback is null ? "" : $" {feedback}")}",
            GuideStepStatus.Done => $"Step done — advancing.{(nextStep is not null ? $" Next: {nextStep.Instruction}" : "")}",
            _ => $"Not yet.{(feedback is null ? "" : $" {feedback}")}{(nextStep is not null ? $" Next: {nextStep.Instruction}" : "")}"
        };
        return new ToolExecutionResult(req.CallId, req.ToolName, true, msg);
    }

    private static GuideStep? ParseGuideStep(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        var instruction = el.TryGetProperty("instruction", out var i) ? i.GetString() : null;
        if (string.IsNullOrWhiteSpace(instruction)) return null;
        NormalizedPoint? target = null;
        if (el.TryGetProperty("target", out var t) && t.ValueKind == JsonValueKind.Object)
        {
            var tx = t.TryGetProperty("x", out var xv) && xv.TryGetDouble(out var xd) ? xd : 500.0;
            var ty = t.TryGetProperty("y", out var yv) && yv.TryGetDouble(out var yd) ? yd : 500.0;
            target = NormalizedPoint.Clamped(tx, ty);
        }
        var label = el.TryGetProperty("target_label", out var l) ? l.GetString() : null;
        return new GuideStep(instruction.Trim(), target, label);
    }

    private ToolExecutionResult ExecuteCreateFiles(ToolCallRequest req, bool preApproved)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var dir = doc.RootElement.TryGetProperty("project_dir", out var d) ? d.GetString() ?? string.Empty : string.Empty;
        if (string.IsNullOrWhiteSpace(dir))
            return new ToolExecutionResult(req.CallId, req.ToolName, false, "create_files_or_code requires a non-empty project_dir.");

        string rootFull;
        try { rootFull = Path.GetFullPath(dir); }
        catch (Exception ex) { return new ToolExecutionResult(req.CallId, req.ToolName, false, $"Invalid project_dir: {ex.Message}"); }

        // Defence in depth behind SafetyPolicyEngine: an unapproved write must stay inside the allowed
        // roots (Auther's job workspaces). Screen text is untrusted input, so a prompt injection must
        // not be able to drop files anywhere on disk.
        if (!preApproved && !SafetyPath.IsInsideAnyRoot(rootFull, AllowedWriteRoots))
        {
            return new ToolExecutionResult(req.CallId, req.ToolName, false,
                $"Refused to write to '{rootFull}': it is outside Auther's job workspaces and the user has not approved this write.");
        }
        Directory.CreateDirectory(rootFull);

        // Validate every path before writing anything so a bad entry can't leave a partial write.
        var pending = new List<(string Rel, string Content, string Full)>();
        if (doc.RootElement.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in files.EnumerateArray())
            {
                var rel = f.TryGetProperty("path", out var p) ? p.GetString() ?? string.Empty : string.Empty;
                var content = f.TryGetProperty("content", out var c) ? c.GetString() ?? string.Empty : string.Empty;
                if (!SafetyPath.TryResolveContained(rootFull, rel, out var full))
                {
                    return new ToolExecutionResult(req.CallId, req.ToolName, false,
                        $"Refused to write '{rel}': path escapes project_dir '{rootFull}'. No files were written.");
                }
                pending.Add((rel, content, full));
            }
        }

        var written = new List<string>();
        foreach (var (_, content, full) in pending)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            written.Add(full);
        }
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Wrote {written.Count} file(s): {string.Join(", ", written)}");
    }

    private ToolExecutionResult ExecuteCreateShortcut(ToolCallRequest req)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? "AutherShortcut" : "AutherShortcut";
        name = Path.GetFileName(name.Trim());
        if (string.IsNullOrWhiteSpace(name)) name = "AutherShortcut";
        var target = doc.RootElement.TryGetProperty("target", out var t) ? t.GetString() ?? string.Empty : string.Empty;
        if (string.IsNullOrWhiteSpace(target))
            return new ToolExecutionResult(req.CallId, req.ToolName, false, "create_windows_shortcut requires a non-empty 'target'.");
        // Control characters would inject extra .url keys (e.g. a UNC IconFile that leaks NTLM); only web links are allowed.
        if (target.Any(char.IsControl) || !Uri.TryCreate(target, UriKind.Absolute, out var targetUri) ||
            (targetUri.Scheme != Uri.UriSchemeHttp && targetUri.Scheme != Uri.UriSchemeHttps))
            return new ToolExecutionResult(req.CallId, req.ToolName, false,
                "create_windows_shortcut only accepts an http(s) URL target without control characters. Nothing was written.");
        var location = doc.RootElement.TryGetProperty("location", out var loc) ? loc.GetString() ?? "desktop" : "desktop";
        var dir = location.Equals("start_menu", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs")
            : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        Directory.CreateDirectory(dir);
        var urlFile = Path.Combine(dir, $"{name}.url");
        File.WriteAllText(urlFile, $"[InternetShortcut]\r\nURL={target}\r\n");
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Created shortcut at {urlFile}.");
    }

    private ToolExecutionResult ExecuteShow3D(ToolCallRequest req)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        Scene3D scene;
        try
        {
            if (doc.RootElement.TryGetProperty("parts", out _))
                scene = DynamicSceneLoader.ParseFromJson(req.ArgumentsJson);
            else
            {
                var preset = doc.RootElement.TryGetProperty("preset", out var p) ? p.GetString() ?? "turbofan_engine" : "turbofan_engine";
                scene = DynamicSceneLoader.LoadPreset(preset);
            }
        }
        catch (Exception ex)
        {
            return new ToolExecutionResult(req.CallId, req.ToolName, false, $"Invalid 3D scene definition: {ex.Message}");
        }
        _studio3D.LoadScene(scene);
        Scene3DRequested?.Invoke(this, scene);
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Loaded DaVinci 3D scene '{scene.Title}' ({scene.Nodes.Count} parts).");
    }

    private ToolExecutionResult ExecuteSpawnAgent(ToolCallRequest req, string? jobId)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var goal = doc.RootElement.TryGetProperty("goal", out var g) ? g.GetString() ?? req.ArgumentsJson : req.ArgumentsJson;
        SpawnAgentRequested?.Invoke(this, new SpawnAgentRequestInfo(goal, jobId));
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Spawned background agent for: {goal}");
    }

    private async Task<ToolExecutionResult> ExecuteMcpAsync(ToolCallRequest req, CancellationToken ct)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var serverId = doc.RootElement.TryGetProperty("server_id", out var s) ? s.GetString() ?? string.Empty : string.Empty;
        var toolName = doc.RootElement.TryGetProperty("tool_name", out var t) ? t.GetString() ?? string.Empty : string.Empty;
        var args = doc.RootElement.TryGetProperty("arguments", out var a) ? a.GetRawText() : "{}";
        var (ok, output) = await _mcp.InvokeToolAsync(serverId, toolName, args, ct);
        return new ToolExecutionResult(req.CallId, req.ToolName, ok, output);
    }

    private async Task<ToolExecutionResult> ExecuteBrowserAsync(ToolCallRequest req, CancellationToken ct)
    {
        // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
        var op = doc.RootElement.TryGetProperty("operation", out var o) ? o.GetString() ?? "snapshot" : "snapshot";
        var payload = doc.RootElement.TryGetProperty("payload", out var p) ? p.GetRawText() : req.ArgumentsJson;
        var output = await _browser.ExecuteAsync(op, payload, ct);

        // The bridge reports failures as JSON {"ok":false,"error":"..."}; don't claim success on those.
        var ok = true;
        string? error = null;
        try
        {
            using var outDoc = JsonDocument.Parse(output);
            if (outDoc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.False)
            {
                ok = false;
                error = outDoc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : null;
            }
        }
        catch { /* non-JSON output is treated as a successful text result */ }

        return new ToolExecutionResult(req.CallId, req.ToolName, ok,
            ok ? output : $"Browser '{op}' failed{(string.IsNullOrWhiteSpace(error) ? "." : $": {error}")}");
    }

    private ToolExecutionResult ExecuteSuggestFollowups(ToolCallRequest req)
    {
        try
        {
            // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
            if (doc.RootElement.TryGetProperty("steps", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                var steps = arr.EnumerateArray()
                    .Select(s => s.GetString()?.Trim())
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Take(4)
                    .Cast<string>()
                    .ToList();
                if (steps.Count > 0)
                {
                    FollowupsRequested?.Invoke(this, steps);
                    return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Showing {steps.Count} follow-up suggestion(s).");
                }
            }
        }
        catch { }
        return new ToolExecutionResult(req.CallId, req.ToolName, false, "suggest_followups requires { steps: [string] }.");
    }

    private ToolExecutionResult ExecutePinCursor(ToolCallRequest req)
    {
        try
        {
            // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
            var x = ReadDouble(doc.RootElement, "x");
            var y = ReadDouble(doc.RootElement, "y");
            if (x == 0 && y == 0 && !doc.RootElement.TryGetProperty("x", out _))
                return new ToolExecutionResult(req.CallId, req.ToolName, false, "pin_cursor requires x and y (0-1000).");
            var label = doc.RootElement.TryGetProperty("label", out var l) ? l.GetString() ?? "Pinned" : "Pinned";
            var holdMs = (int)Math.Clamp(ReadDouble(doc.RootElement, "hold_ms", 30000), 1000, 300000);
            var pinDisplay = ActionDisplay();
            PinCursorRequested?.Invoke(this, (new NormalizedPoint(CoordinateMath.ClampNorm(x), CoordinateMath.ClampNorm(y)), label, holdMs, pinDisplay));
            return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Cursor pinned at ({x:F0},{y:F0}) for {holdMs / 1000}s.");
        }
        catch (Exception ex)
        {
            return new ToolExecutionResult(req.CallId, req.ToolName, false, $"pin_cursor failed: {ex.Message}");
        }
    }

    private ToolExecutionResult ExecuteScroll(ToolCallRequest req)
    {
        try
        {
            // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
            var root = doc.RootElement;
            var direction = root.TryGetProperty("direction", out var d) ? d.GetString() ?? "down" : "down";
            if (direction is not ("up" or "down"))
                return new ToolExecutionResult(req.CallId, req.ToolName, false, "scroll_screen direction must be 'up' or 'down'.");
            var notches = (int)Math.Clamp(ReadDouble(root, "amount", 3), 1, 50);
            var display = ActionDisplay();
            NormalizedPoint? hoverAt = null;
            if (root.TryGetProperty("x", out _) || root.TryGetProperty("y", out _))
            {
                var raw = NormalizedPoint.Clamped(ReadDouble(root, "x", 500), ReadDouble(root, "y", 500));
                hoverAt = UiaSnapper.SnapPoint(raw, _uia.GetInteractiveControls(display)).Point;
            }
            _input.Scroll(display, hoverAt, direction, notches);
            // Only move the companion cursor when a hover point was actually used; otherwise the scroll
            // happened at the user's cursor and flying to the centre would be misleading.
            if (hoverAt is { } hoverPoint)
                CursorActionRequested?.Invoke(this, (hoverPoint, $"Scrolled {direction}", display));
            return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Scrolled {direction} {notches} notch(es). {PostActionState()}");
        }
        catch (Exception ex)
        {
            return new ToolExecutionResult(req.CallId, req.ToolName, false, $"scroll_screen failed: {ex.Message}");
        }
    }

    private async Task<ToolExecutionResult> ExecuteWaitAsync(ToolCallRequest req, CancellationToken ct)
    {
        var ms = 500;
        try
        {
            // Empty or malformed arguments (common with local models) become a failed result instead of an exception.
        using var doc = TryParseArgs(req, out var argError);
        if (doc is null) return argError!;
            ms = (int)Math.Clamp(ReadDouble(doc.RootElement, "ms", 500), 50, 10000);
        }
        catch { }
        await Task.Delay(ms, ct);
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Waited {ms}ms.");
    }

    /// <summary>Observable post-action state (computer-use "verify, don't assume" pattern):
    /// mutation tools report the foreground window after acting so the model can confirm the world changed.</summary>
    private string PostActionState()
    {
        try
        {
            var fg = _uia.GetForegroundSignature();
            return $"[Now foreground: {fg.ProcessName} — \"{fg.WindowTitle}\"]";
        }
        catch { return string.Empty; }
    }

    private DisplayInfo ActionDisplay() => TurnDisplay ?? _capture.GetActiveDisplay();

    private static double ReadDouble(JsonElement el, string prop, double fallback = 0) =>
        el.TryGetProperty(prop, out var v) && v.TryGetDouble(out var d) ? d : fallback;

    /// <summary>Parses a tool's arguments: empty arguments count as an empty object and malformed JSON yields a failed result instead of an exception.</summary>
    private static JsonDocument? TryParseArgs(ToolCallRequest req, out ToolExecutionResult? error)
    {
        error = null;
        var json = string.IsNullOrWhiteSpace(req.ArgumentsJson) ? "{}" : req.ArgumentsJson;
        try
        {
            var doc = JsonDocument.Parse(json);
            // Handlers read properties from the root, so a bare null/array/number is as unusable as malformed JSON.
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                error = new ToolExecutionResult(req.CallId, req.ToolName, false,
                    $"Invalid arguments for '{req.ToolName}': expected a JSON object.");
                return null;
            }
            return doc;
        }
        catch (JsonException ex)
        {
            error = new ToolExecutionResult(req.CallId, req.ToolName, false,
                $"Invalid arguments for '{req.ToolName}': malformed JSON ({ex.Message}). Retry with a valid JSON object.");
            return null;
        }
    }

    private static bool TryReadFiniteCoordinate(JsonElement el, string prop, out double value)
    {
        value = 0;
        return el.TryGetProperty(prop, out var element) &&
            element.ValueKind == JsonValueKind.Number &&
            element.TryGetDouble(out value) &&
            double.IsFinite(value);
    }
}
