using System.Diagnostics;
using System.Text.Json;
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
    public event EventHandler<(string Action, string Title, string Markdown, bool Append)>? NotepadCommand;
    public event EventHandler<Scene3D>? Scene3DRequested;
    public event EventHandler<SpawnAgentRequestInfo>? SpawnAgentRequested;
    public event EventHandler<(NormalizedPoint Target, string Label)>? CursorActionRequested;
    public event EventHandler<(string Goal, GuideStep Step)>? GuideTaskRequested;
    public event EventHandler<GuideStepReport>? GuideStepReported;
    public event EventHandler<IReadOnlyList<string>>? FollowupsRequested;
    public event EventHandler<(NormalizedPoint Target, string Label, int HoldMs)>? PinCursorRequested;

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
            CanonicalTools.ManageNotepad => ExecuteNotepad(request),
            CanonicalTools.GoogleSearch => ExecuteGoogleSearch(request),
            CanonicalTools.CreateFilesOrCode => ExecuteCreateFiles(request),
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
                using var doc = JsonDocument.Parse(req.ArgumentsJson);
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
                        Label = query
                    }
                ], $"Found \"{query}\" on screen");
                CursorActionRequested?.Invoke(this, (match.Bounds.Center, $"Found: {query}"));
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

    private async Task<ToolExecutionResult> ExecuteDrawAsync(ToolCallRequest req, CancellationToken ct)
    {
        var display = _capture.GetPrimaryDisplay();
        var controls = _uia.GetInteractiveControls(display);

        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.ArgumentsJson) ? "{}" : req.ArgumentsJson);
        string? caption = doc.RootElement.TryGetProperty("caption", out var cap) ? cap.GetString() : null;

        async Task<List<DrawElement>> ParseElements(JsonElement arr)
        {
            var elements = new List<DrawElement>();
            foreach (var item in arr.EnumerateArray())
            {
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

                // Optional OCR text targeting: resolve real screen location for target_text!
                if (item.TryGetProperty("target_text", out var tt) && !string.IsNullOrWhiteSpace(tt.GetString()) && _screenReader is not null)
                {
                    var foundRect = await _screenReader.FindTextBoundsAsync(tt.GetString()!, ct);
                    if (foundRect is { } r)
                    {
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
                }
                else if (kind is DrawElementKind.Pointer or DrawElementKind.Circle or DrawElementKind.NumberBubble)
                {
                    var snapped = UiaSnapper.SnapPoint(new NormalizedPoint(x, y), controls);
                    x = snapped.Point.X;
                    y = snapped.Point.Y;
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
                    FontSize = ReadDouble(item, "font_size", 22)
                });
            }
            return elements;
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
                var stepElements = step.TryGetProperty("elements", out var se) && se.ValueKind == JsonValueKind.Array
                    ? await ParseElements(se)
                    : [];

                if (stepElements.Count > 0)
                    _overlay.AppendElements(stepElements, stepCaption);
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
            return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Played {played}-step drawing program.");
        }

        var elements = doc.RootElement.TryGetProperty("elements", out var arr) && arr.ValueKind == JsonValueKind.Array
            ? await ParseElements(arr)
            : [];
        _overlay.ShowElements(elements, caption);
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Rendered {elements.Count} pen-stroke element(s).");
    }

    private async Task<ToolExecutionResult> ExecuteClickAsync(ToolCallRequest req, CancellationToken ct)
    {
        var display = _capture.GetPrimaryDisplay();
        var controls = _uia.GetInteractiveControls(display);
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        var root = doc.RootElement;
        var button = root.TryGetProperty("button", out var b) ? b.GetString() ?? "left" : "left";

        NormalizedPoint target;
        var resolvedVia = "coords";
        if (root.TryGetProperty("target_name", out var tn) && !string.IsNullOrWhiteSpace(tn.GetString()))
        {
            var queryName = tn.GetString()!;
            var found = UiaSnapper.FindControlByName(queryName, controls);
            if (found is not null)
            {
                target = found.Bounds.Center;
                resolvedVia = "uia";
            }
            else if (_screenReader is not null && await _screenReader.FindTextBoundsAsync(queryName, ct) is { } ocrRect)
            {
                target = ocrRect.Center;
                resolvedVia = "ocr";
            }
            else
            {
                target = NormalizedPoint.Clamped(ReadDouble(root, "x", 500), ReadDouble(root, "y", 500));
            }
        }
        else
        {
            var raw = NormalizedPoint.Clamped(ReadDouble(root, "x", 500), ReadDouble(root, "y", 500));
            target = UiaSnapper.SnapPoint(raw, controls).Point;
        }

        _overlay.FlashClickTarget(target, button);
        CursorActionRequested?.Invoke(this, (target, $"Clicking ({target.X:F0}, {target.Y:F0})"));
        _input.ClickAt(target, display, button);
        return new ToolExecutionResult(req.CallId, req.ToolName, true,
            $"Clicked ({target.X:F0}, {target.Y:F0}) [{button}, via {resolvedVia}]. {PostActionState()}");
    }

    private ToolExecutionResult ExecuteTypeOrHotkey(ToolCallRequest req)
    {
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        if (doc.RootElement.TryGetProperty("text", out var t) && !string.IsNullOrEmpty(t.GetString()))
            _input.TypeText(t.GetString()!);
        if (doc.RootElement.TryGetProperty("keys", out var k) && k.ValueKind == JsonValueKind.Array)
        {
            var keys = k.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(s => s.Length > 0).ToList();
            _input.SendHotkeys(keys);
        }
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Input dispatched. {PostActionState()}");
    }

    private ToolExecutionResult ExecuteDrag(ToolCallRequest req)
    {
        var display = _capture.GetPrimaryDisplay();
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        var from = NormalizedPoint.Clamped(ReadDouble(doc.RootElement, "from_x"), ReadDouble(doc.RootElement, "from_y"));
        var to = NormalizedPoint.Clamped(ReadDouble(doc.RootElement, "to_x"), ReadDouble(doc.RootElement, "to_y"));
        _input.DragAndDrop(from, to, display);
        return new ToolExecutionResult(req.CallId, req.ToolName, true, "Drag completed.");
    }

    private ToolExecutionResult ExecuteOpenApp(ToolCallRequest req)
    {
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        var app = doc.RootElement.TryGetProperty("app_name", out var a) ? a.GetString() ?? string.Empty : string.Empty;
        var ok = _input.OpenOrFocusApp(app);
        return new ToolExecutionResult(req.CallId, req.ToolName, ok,
            ok ? $"Opened/focused '{app}'. {PostActionState()}" : $"Failed to open '{app}'.");
    }

    private ToolExecutionResult ExecuteSwitchWindow(ToolCallRequest req)
    {
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        var mode = doc.RootElement.TryGetProperty("mode", out var m) ? m.GetString() ?? string.Empty : string.Empty;
        var target = doc.RootElement.TryGetProperty("target", out var t) ? t.GetString() : null;
        var ok = _input.SwitchWindow(mode, target);
        return new ToolExecutionResult(req.CallId, req.ToolName, ok, ok ? $"Switched ({mode})." : "Switch failed.");
    }

    private ToolExecutionResult ExecuteNotepad(ToolCallRequest req)
    {
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        var action = doc.RootElement.TryGetProperty("action", out var a) ? a.GetString() ?? "open" : "open";
        var title = doc.RootElement.TryGetProperty("title", out var t) ? t.GetString() ?? "Ink Note" : "Ink Note";
        var md = doc.RootElement.TryGetProperty("markdown_content", out var m) ? m.GetString() ?? string.Empty : string.Empty;
        var append = doc.RootElement.TryGetProperty("append", out var ap) && ap.ValueKind == JsonValueKind.True;
        NotepadCommand?.Invoke(this, (action, title, md, append));
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Ink Note '{title}' ({action}).");
    }

    private ToolExecutionResult ExecuteGoogleSearch(ToolCallRequest req)
    {
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        var query = doc.RootElement.TryGetProperty("query", out var q) ? q.GetString() ?? string.Empty : string.Empty;
        var url = "https://www.google.com/search?q=" + Uri.EscapeDataString(query);
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Opened search for '{query}'.");
    }

    private ToolExecutionResult ExecuteGuideTask(ToolCallRequest req)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.ArgumentsJson) ? "{}" : req.ArgumentsJson);
        var root = doc.RootElement;
        var goal = root.TryGetProperty("goal", out var g) ? g.GetString() ?? string.Empty : string.Empty;
        var step = ParseGuideStep(root.TryGetProperty("first_step", out var fs) ? fs : default);
        if (step is null)
            return new ToolExecutionResult(req.CallId, req.ToolName, false, "guide_task requires { goal, first_step: { instruction } }.");

        GuideTaskRequested?.Invoke(this, (goal, step));

        // Spotlight the step target on the overlay when one was provided.
        if (step.Target is { } target)
        {
            var display = _capture.GetPrimaryDisplay();
            var controls = _uia.GetInteractiveControls(display);
            var snapped = UiaSnapper.SnapPoint(target, controls);
            _overlay.ShowElements(
            [
                new DrawElement
                {
                    Kind = DrawElementKind.Circle,
                    X = snapped.Point.X,
                    Y = snapped.Point.Y,
                    Radius = 42,
                    Color = "#F5A623",
                    Label = step.TargetLabel ?? step.Instruction
                }
            ], step.Instruction);
            CursorActionRequested?.Invoke(this, (snapped.Point, step.TargetLabel ?? step.Instruction));
        }

        return new ToolExecutionResult(req.CallId, req.ToolName, true,
            $"Guiding toward \"{goal}\". Current step: {step.Instruction}");
    }

    private ToolExecutionResult ExecuteReportGuideStep(ToolCallRequest req)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.ArgumentsJson) ? "{}" : req.ArgumentsJson);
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

    private ToolExecutionResult ExecuteCreateFiles(ToolCallRequest req)
    {
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        var dir = doc.RootElement.TryGetProperty("project_dir", out var d) ? d.GetString() ?? string.Empty : string.Empty;
        if (string.IsNullOrWhiteSpace(dir))
            return new ToolExecutionResult(req.CallId, req.ToolName, false, "create_files_or_code requires a non-empty project_dir.");

        string rootFull;
        try { rootFull = Path.GetFullPath(dir); }
        catch (Exception ex) { return new ToolExecutionResult(req.CallId, req.ToolName, false, $"Invalid project_dir: {ex.Message}"); }
        Directory.CreateDirectory(rootFull);

        var written = new List<string>();
        if (doc.RootElement.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in files.EnumerateArray())
            {
                var rel = f.TryGetProperty("path", out var p) ? p.GetString() ?? string.Empty : string.Empty;
                var content = f.TryGetProperty("content", out var c) ? c.GetString() ?? string.Empty : string.Empty;
                if (!SafetyPath.TryResolveContained(rootFull, rel, out var full))
                {
                    return new ToolExecutionResult(req.CallId, req.ToolName, false,
                        $"Refused to write '{rel}': path escapes project_dir '{rootFull}'.");
                }
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, content);
                written.Add(full);
            }
        }
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Wrote {written.Count} file(s): {string.Join(", ", written)}");
    }

    private ToolExecutionResult ExecuteCreateShortcut(ToolCallRequest req)
    {
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        var name = doc.RootElement.TryGetProperty("name", out var n) ? n.GetString() ?? "AutherShortcut" : "AutherShortcut";
        var target = doc.RootElement.TryGetProperty("target", out var t) ? t.GetString() ?? string.Empty : string.Empty;
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var urlFile = Path.Combine(desktop, $"{name}.url");
        File.WriteAllText(urlFile, $"[InternetShortcut]\r\nURL={target}\r\n");
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Created shortcut at {urlFile}.");
    }

    private ToolExecutionResult ExecuteShow3D(ToolCallRequest req)
    {
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        Scene3D scene;
        if (doc.RootElement.TryGetProperty("parts", out _))
            scene = DynamicSceneLoader.ParseFromJson(req.ArgumentsJson);
        else
        {
            var preset = doc.RootElement.TryGetProperty("preset", out var p) ? p.GetString() ?? "turbofan_engine" : "turbofan_engine";
            scene = DynamicSceneLoader.LoadPreset(preset);
        }
        _studio3D.LoadScene(scene);
        Scene3DRequested?.Invoke(this, scene);
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Loaded DaVinci 3D scene '{scene.Title}' ({scene.Nodes.Count} parts).");
    }

    private ToolExecutionResult ExecuteSpawnAgent(ToolCallRequest req, string? jobId)
    {
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        var goal = doc.RootElement.TryGetProperty("goal", out var g) ? g.GetString() ?? req.ArgumentsJson : req.ArgumentsJson;
        SpawnAgentRequested?.Invoke(this, new SpawnAgentRequestInfo(goal, jobId));
        return new ToolExecutionResult(req.CallId, req.ToolName, true, $"Spawned background agent for: {goal}");
    }

    private async Task<ToolExecutionResult> ExecuteMcpAsync(ToolCallRequest req, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        var serverId = doc.RootElement.TryGetProperty("server_id", out var s) ? s.GetString() ?? string.Empty : string.Empty;
        var toolName = doc.RootElement.TryGetProperty("tool_name", out var t) ? t.GetString() ?? string.Empty : string.Empty;
        var args = doc.RootElement.TryGetProperty("arguments", out var a) ? a.GetRawText() : "{}";
        var (ok, output) = await _mcp.InvokeToolAsync(serverId, toolName, args, ct);
        return new ToolExecutionResult(req.CallId, req.ToolName, ok, output);
    }

    private async Task<ToolExecutionResult> ExecuteBrowserAsync(ToolCallRequest req, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(req.ArgumentsJson);
        var op = doc.RootElement.TryGetProperty("operation", out var o) ? o.GetString() ?? "snapshot" : "snapshot";
        var payload = doc.RootElement.TryGetProperty("payload", out var p) ? p.GetRawText() : req.ArgumentsJson;
        var output = await _browser.ExecuteAsync(op, payload, ct);
        return new ToolExecutionResult(req.CallId, req.ToolName, true, output);
    }

    private ToolExecutionResult ExecuteSuggestFollowups(ToolCallRequest req)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.ArgumentsJson) ? "{}" : req.ArgumentsJson);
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
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.ArgumentsJson) ? "{}" : req.ArgumentsJson);
            var x = ReadDouble(doc.RootElement, "x");
            var y = ReadDouble(doc.RootElement, "y");
            if (x == 0 && y == 0 && !doc.RootElement.TryGetProperty("x", out _))
                return new ToolExecutionResult(req.CallId, req.ToolName, false, "pin_cursor requires x and y (0-1000).");
            var label = doc.RootElement.TryGetProperty("label", out var l) ? l.GetString() ?? "Pinned" : "Pinned";
            var holdMs = (int)Math.Clamp(ReadDouble(doc.RootElement, "hold_ms", 30000), 1000, 300000);
            PinCursorRequested?.Invoke(this, (new NormalizedPoint(CoordinateMath.ClampNorm(x), CoordinateMath.ClampNorm(y)), label, holdMs));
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
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.ArgumentsJson) ? "{}" : req.ArgumentsJson);
            var root = doc.RootElement;
            var direction = root.TryGetProperty("direction", out var d) ? d.GetString() ?? "down" : "down";
            if (direction is not ("up" or "down"))
                return new ToolExecutionResult(req.CallId, req.ToolName, false, "scroll_screen direction must be 'up' or 'down'.");
            var notches = (int)Math.Clamp(ReadDouble(root, "amount", 3), 1, 50);
            var display = _capture.GetPrimaryDisplay();
            NormalizedPoint? hoverAt = null;
            if (root.TryGetProperty("x", out _) || root.TryGetProperty("y", out _))
            {
                var raw = NormalizedPoint.Clamped(ReadDouble(root, "x", 500), ReadDouble(root, "y", 500));
                hoverAt = UiaSnapper.SnapPoint(raw, _uia.GetInteractiveControls(display)).Point;
            }
            _input.Scroll(display, hoverAt, direction, notches);
            CursorActionRequested?.Invoke(this, (hoverAt ?? new NormalizedPoint(500, 500), $"Scrolled {direction}"));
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
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(req.ArgumentsJson) ? "{}" : req.ArgumentsJson);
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

    private static double ReadDouble(JsonElement el, string prop, double fallback = 0) =>
        el.TryGetProperty(prop, out var v) && v.TryGetDouble(out var d) ? d : fallback;
}
