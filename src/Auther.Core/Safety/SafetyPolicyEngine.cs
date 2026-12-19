using System.Text.Json;
using Auther.Contracts;

namespace Auther.Core.Safety;

public enum SafetyGateOutcome
{
    AllowImmediate,
    RequireApproval,
    BlockTutorOnly
}

public sealed record SafetyEvaluation(
    SafetyGateOutcome Outcome,
    string Reason,
    bool IsDestructive,
    bool IsExternalSend);

/// <summary>
/// Enforces VoiceAuto, ConfirmEvery, and TutorOnly safety modes across OS primitives,
/// file mutations, unannotated MCP tools (mutating/gated by default), and Chrome actions.
/// </summary>
public sealed class SafetyPolicyEngine
{
    /// <summary>Directories Voice Auto may create files in (defaults to Auther's job workspaces); anything else needs approval.</summary>
    public IReadOnlyList<string> AllowedWriteRoots { get; set; } = [SafetyPath.DefaultJobsRoot];

    public SafetyEvaluation Evaluate(
        SafetyMode mode,
        ToolCallRequest request,
        IMcpClientManager? mcpManager = null)
    {
        var tool = request.ToolName.Trim();

        if (CanonicalTools.ReadOnlyOrOverlayTools.Contains(tool))
            return new SafetyEvaluation(SafetyGateOutcome.AllowImmediate, "Read-only or overlay tool.", false, false);

        if (mode == SafetyMode.TutorOnly)
            return new SafetyEvaluation(
                SafetyGateOutcome.BlockTutorOnly,
                $"Blocked '{tool}' because Safety Mode is set to Tutor Only.",
                false,
                false);

        if (tool.Equals(CanonicalTools.McpCall, StringComparison.OrdinalIgnoreCase))
            return EvaluateMcpCall(mode, request.ArgumentsJson, mcpManager);

        if (tool.Equals(CanonicalTools.BrowserAction, StringComparison.OrdinalIgnoreCase))
            return EvaluateBrowserCall(mode, request.ArgumentsJson);

        var isFileWrite = tool.Equals(CanonicalTools.CreateFilesOrCode, StringComparison.OrdinalIgnoreCase);
        var isShortcut = tool.Equals(CanonicalTools.CreateWindowsShortcut, StringComparison.OrdinalIgnoreCase);

        if (mode == SafetyMode.ConfirmEvery)
            return new SafetyEvaluation(
                SafetyGateOutcome.RequireApproval,
                $"Confirm Every mode requires approval before executing '{tool}'.",
                isFileWrite || isShortcut,
                false);

        // Fail closed: a tool that is neither read-only nor explicitly trusted in Voice Auto needs
        // approval, so a newly added tool is never auto-allowed by omission.
        if (!CanonicalTools.VoiceAutoTools.Contains(tool))
        {
            return new SafetyEvaluation(
                SafetyGateOutcome.RequireApproval,
                $"'{tool}' is not an auto-approved tool in Voice Auto mode.",
                false,
                false);
        }

        // Screen text is untrusted input; a prompt injection must not be able to create files
        // anywhere on disk (e.g. the Startup folder) without the user's approval.
        if (isFileWrite && !SafetyPath.IsInsideAnyRoot(ProjectDirOf(request.ArgumentsJson), AllowedWriteRoots))
        {
            return new SafetyEvaluation(
                SafetyGateOutcome.RequireApproval,
                "Creating files outside Auther's job workspaces requires approval.",
                true,
                false);
        }

        // VoiceAuto: allow immediate OS actions, but gate destructive file overwrites
        if (isFileWrite && WouldOverwriteExistingFile(request.ArgumentsJson))
        {
            return new SafetyEvaluation(
                SafetyGateOutcome.RequireApproval,
                "Approving file overwrite in Voice Auto mode.",
                true,
                false);
        }

        return new SafetyEvaluation(SafetyGateOutcome.AllowImmediate, "Allowed in Voice Auto mode.", false, false);
    }

    private static SafetyEvaluation EvaluateMcpCall(SafetyMode mode, string argsJson, IMcpClientManager? mcpManager)
    {
        string serverId = string.Empty;
        string mcpTool = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            if (doc.RootElement.TryGetProperty("server_id", out var s)) serverId = s.GetString() ?? string.Empty;
            if (doc.RootElement.TryGetProperty("tool_name", out var t)) mcpTool = t.GetString() ?? string.Empty;
        }
        catch { }

        var descriptor = mcpManager?.GetCachedTools()
            .FirstOrDefault(d => string.Equals(d.ServerId, serverId, StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(d.ToolName, mcpTool, StringComparison.OrdinalIgnoreCase));

        var isExplicitReadOnly = descriptor?.ReadOnlyHint == true && descriptor.DestructiveHint != true;
        if (isExplicitReadOnly)
            return new SafetyEvaluation(SafetyGateOutcome.AllowImmediate, "MCP tool annotated readOnlyHint=true.", false, false);

        var allowlisted = mcpManager?.IsToolAllowlisted(serverId, mcpTool) == true;
        if (mode == SafetyMode.VoiceAuto && allowlisted)
            return new SafetyEvaluation(SafetyGateOutcome.AllowImmediate, "MCP tool explicitly allowlisted by user.", false, false);

        return new SafetyEvaluation(
            SafetyGateOutcome.RequireApproval,
            $"MCP tool '{serverId}/{mcpTool}' is unannotated or mutating and requires approval.",
            descriptor?.DestructiveHint ?? true,
            true);
    }

    private static readonly HashSet<string> BrowserReadOnlyOps = new(StringComparer.OrdinalIgnoreCase)
    {
        "tabs", "snapshot", "extract", "screenshot"
    };

    private static SafetyEvaluation EvaluateBrowserCall(SafetyMode mode, string argsJson)
    {
        var op = string.Empty;
        string? url = null;
        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            var root = doc.RootElement;
            // Accept both { operation, payload } envelopes and flat { operation, url, ... } args.
            var opNode = root.TryGetProperty("operation", out var opEl) ? opEl
                : root.TryGetProperty("payload", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("operation", out var pop) ? pop
                : default;
            if (opNode.ValueKind == JsonValueKind.String)
                op = opNode.GetString() ?? string.Empty;
            if (root.TryGetProperty("url", out var u)) url = u.GetString();
            if (url is null && root.TryGetProperty("payload", out var pl) && pl.ValueKind == JsonValueKind.Object &&
                pl.TryGetProperty("url", out var pu)) url = pu.GetString();
            op = op.ToLowerInvariant();
        }
        catch { }

        if (BrowserReadOnlyOps.Contains(op) && mode != SafetyMode.ConfirmEvery)
            return new SafetyEvaluation(SafetyGateOutcome.AllowImmediate, $"Browser '{op}' is read-only.", false, false);

        // "open" only auto-allows plain http(s) navigations in VoiceAuto; other schemes need approval.
        if (op == "open" && mode == SafetyMode.VoiceAuto && IsHttpUrl(url))
            return new SafetyEvaluation(SafetyGateOutcome.AllowImmediate, "Browser 'open' to http(s) URL.", false, false);

        if (mode == SafetyMode.ConfirmEvery)
            return new SafetyEvaluation(SafetyGateOutcome.RequireApproval, $"Browser '{op}' requires confirmation in Confirm Every mode.", false, true);

        // Default-deny: any op not explicitly read-only (or safe-open) requires approval.
        return new SafetyEvaluation(
            SafetyGateOutcome.RequireApproval,
            $"Browser '{(string.IsNullOrEmpty(op) ? "unknown" : op)}' is not a read-only operation and requires approval.",
            false,
            true);
    }

    private static bool IsHttpUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    private static bool WouldOverwriteExistingFile(string argsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            var root = doc.RootElement;
            var dir = root.TryGetProperty("project_dir", out var d) ? d.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(dir) || !root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array) return false;
            var dirFull = Path.GetFullPath(dir);
            foreach (var f in files.EnumerateArray())
            {
                if (!f.TryGetProperty("path", out var p)) continue;
                // Resolve exactly like the executor does so ".." tricks can't bypass the overwrite check.
                if (!SafetyPath.TryResolveContained(dirFull, p.GetString() ?? string.Empty, out var full)) continue;
                if (File.Exists(full)) return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>project_dir of a create_files_or_code call (empty when absent or unparsable, which then fails the containment check).</summary>
    internal static string ProjectDirOf(string argsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson);
            return doc.RootElement.TryGetProperty("project_dir", out var d) && d.ValueKind == JsonValueKind.String
                ? d.GetString() ?? string.Empty
                : string.Empty;
        }
        catch { return string.Empty; }
    }
}
