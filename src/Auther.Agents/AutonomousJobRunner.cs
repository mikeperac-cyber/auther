using System.Text;
using System.Text.Json;
using Auther.Contracts;
using Auther.Core.Llm;
using Auther.Core.OneBrain;
using Auther.Core.Storage;

namespace Auther.Agents;

/// <summary>
/// Autonomous background job runner with persistent workspaces, live plan progress,
/// durable SQLite suspension for approval-gated actions (surviving restarts),
/// full conversation checkpoints so approved jobs resume their agent loop,
/// and automatic report handoff back to OneBrain.
/// </summary>
public sealed class AutonomousJobRunner
{
    private const int MaxAgentRounds = 6;
    /// <summary>spawn_agent may nest at most this deep (user/routine = 0).</summary>
    public const int MaxSpawnDepth = 2;
    /// <summary>Hard cap on concurrently active jobs to bound LLM/tool load.</summary>
    public const int MaxActiveJobs = 8;

    /// <summary>Conversation checkpoint persisted inside AgentJobSnapshot.ConversationStateJson.</summary>
    private sealed record JobConversationState(
        string ProfileId,
        List<ChatMessage> Messages,
        int NextRound,
        List<ToolCallRequest> PendingCalls,
        string FinalReply);

    private sealed record DrainResult(bool Suspended, string? ApprovalId, string? ToolName);

    private readonly AutherDatabase _db;
    private readonly JobWorkspaceManager _workspaces;
    private readonly UniversalLlmRouter _llm;
    private readonly DesktopToolExecutor _tools;
    private readonly OneBrainSession _oneBrain;

    public event EventHandler<AgentJobSnapshot>? JobUpdated;
    /// <summary>Raised after a pending approval row is claimed, so every surface (notch card, Work Shelf) can clear it.</summary>
    public event EventHandler<string>? ApprovalResolved;

    public AutonomousJobRunner(
        AutherDatabase db,
        JobWorkspaceManager workspaces,
        UniversalLlmRouter llm,
        DesktopToolExecutor tools,
        OneBrainSession oneBrain)
    {
        _db = db;
        _workspaces = workspaces;
        _llm = llm;
        _tools = tools;
        _oneBrain = oneBrain;
    }

    public IReadOnlyList<AgentJobSnapshot> ListJobs() => _db.LoadJobs();
    public IReadOnlyList<ApprovalRequest> ListPendingApprovals() => _db.LoadPendingApprovals();

    public async Task<AgentJobSnapshot> StartJobAsync(
        ProviderProfile profile,
        string title,
        string goal,
        SafetyMode safetyMode,
        CancellationToken ct = default,
        int spawnDepth = 0)
    {
        var now = DateTimeOffset.UtcNow;
        if (spawnDepth > MaxSpawnDepth || CountActiveJobs() >= MaxActiveJobs)
        {
            var reason = spawnDepth > MaxSpawnDepth
                ? $"spawn_agent depth limit ({MaxSpawnDepth}) exceeded."
                : $"Too many active jobs (limit {MaxActiveJobs}).";
            var blocked = new AgentJobSnapshot(
                JobId: $"job-{now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..4]}",
                Title: title,
                Goal: goal,
                Status: AgentJobStatus.Failed,
                WorkspacePath: string.Empty,
                Plan: [],
                Summary: reason,
                OutputFiles: [],
                Citations: [],
                PendingApprovalId: null,
                CreatedAt: now,
                UpdatedAt: now,
                SpawnDepth: spawnDepth);
            PersistAndNotify(blocked);
            return blocked;
        }

        var jobId = $"job-{now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..4]}";
        var workspace = _workspaces.CreateWorkspace(jobId, title, goal);

        var job = new AgentJobSnapshot(
            JobId: jobId,
            Title: title,
            Goal: goal,
            Status: AgentJobStatus.Running,
            WorkspacePath: workspace,
            Plan:
            [
                new AgentPlanStep("Analyze goal & workspace context", "in_progress"),
                new AgentPlanStep("Execute required tools", "pending"),
                new AgentPlanStep("Write verified deliverable report", "pending")
            ],
            Summary: null,
            OutputFiles: [],
            Citations: [],
            PendingApprovalId: null,
            CreatedAt: now,
            UpdatedAt: now,
            SpawnDepth: spawnDepth);

        PersistAndNotify(job);

        var memoryPath = Path.Combine(workspace, ".auther", "memory.md");
        var memoryBlock = File.Exists(memoryPath)
            ? $"\nWorkspace memory (.auther/memory.md — keep it updated via create_files_or_code as you learn durable facts):\n{File.ReadAllText(memoryPath)}"
            : string.Empty;

        var messages = new List<ChatMessage>
        {
            new("system", $"""
                You are an autonomous Auther background agent. Workspace: {workspace}.
                You have multi-step tool execution: read the screen (read_screen_text), write deliverables to {Path.Combine(workspace, "output")} via create_files_or_code, open Ink Notes, invoke MCP integrations, or browse Chrome.
                Never claim an action succeeded unless a tool confirmed it. Conclude with a crisp executive summary.{memoryBlock}
                """),
            new("user", goal)
        };

        var citations = new List<AgentCitation>();
        var finalReply = new StringBuilder();

        // Only in-band LLM errors are handled inside the loop; anything else (timeout, I/O, a throwing
        // tool) must still land the job in a terminal state or it lingers as a Running zombie that
        // counts toward the active-job limit forever.
        try
        {
            return await RunAgentRoundsAsync(job, workspace, profile, messages, citations, finalReply, safetyMode, 0, ct);
        }
        catch (Exception ex)
        {
            return FailJob(job, workspace, ex, ct);
        }
    }

    /// <summary>
    /// Runs the ReAct tool loop from <paramref name="startRound"/> until completion,
    /// durable suspension on approval, or LLM error. Shared by StartJobAsync and resume.
    /// </summary>
    private async Task<AgentJobSnapshot> RunAgentRoundsAsync(
        AgentJobSnapshot job,
        string workspace,
        ProviderProfile profile,
        List<ChatMessage> messages,
        List<AgentCitation> citations,
        StringBuilder finalReply,
        SafetyMode safetyMode,
        int startRound,
        CancellationToken ct)
    {
        for (var round = startRound; round < MaxAgentRounds; round++)
        {
            var reply = new StringBuilder();
            var calls = new List<ToolCallRequest>();
            await foreach (var chunk in _llm.StreamChatAsync(profile, messages, OneBrainSession.BuildToolsSchemaJson(), ct))
            {
                if (!string.IsNullOrEmpty(chunk.Error))
                {
                    job = job with
                    {
                        Status = AgentJobStatus.Failed,
                        Summary = chunk.Error,
                        ConversationStateJson = null,
                        UpdatedAt = DateTimeOffset.UtcNow
                    };
                    PersistAndNotify(job);
                    return job;
                }
                if (!string.IsNullOrEmpty(chunk.DeltaText)) reply.Append(chunk.DeltaText);
                if (chunk.CompletedToolCall is not null) calls.Add(chunk.CompletedToolCall);
            }

            if (reply.Length > 0)
            {
                finalReply.AppendLine(reply.ToString().Trim());
                messages.Add(new ChatMessage("assistant", reply.ToString().Trim()));
            }

            if (calls.Count == 0) break;

            job = job with
            {
                Plan =
                [
                    new AgentPlanStep("Analyze goal & workspace context", "done"),
                    new AgentPlanStep($"Execute tools (step {round + 1}: {string.Join(", ", calls.Select(c => c.ToolName))})", "in_progress"),
                    new AgentPlanStep("Write verified deliverable report", "pending")
                ],
                UpdatedAt = DateTimeOffset.UtcNow
            };
            PersistAndNotify(job);

            var queue = new Queue<ToolCallRequest>(calls);
            var drain = await DrainCallQueueAsync(job, messages, citations, queue, safetyMode, ct, j =>
            {
                job = j;
                PersistAndNotify(j);
            });
            if (drain.Suspended)
            {
                // Durable suspension: survives app restarts until resolved via ResolveApprovalAsync.
                var state = new JobConversationState(profile.Id, messages, round + 1, queue.ToList(), finalReply.ToString());
                job = job with
                {
                    Status = AgentJobStatus.WaitingForApproval,
                    PendingApprovalId = drain.ApprovalId,
                    Summary = $"Paused awaiting approval for '{drain.ToolName}'.",
                    Citations = citations,
                    ConversationStateJson = JsonSerializer.Serialize(state),
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                _workspaces.AppendReport(workspace, $"Paused for approval `{drain.ApprovalId}` on `{drain.ToolName}`.");
                PersistAndNotify(job);
                return job;
            }
        }

        return await FinalizeJobAsync(job, workspace, finalReply, citations);
    }

    /// <summary>
    /// Executes queued tool calls in order, appending observations to <paramref name="messages"/>.
    /// On the first approval-gated call, flushes partial observations and returns Suspended
    /// with the remaining (unexecuted) calls left in the queue for the checkpoint.
    /// </summary>
    private async Task<DrainResult> DrainCallQueueAsync(
        AgentJobSnapshot job,
        List<ChatMessage> messages,
        List<AgentCitation> citations,
        Queue<ToolCallRequest> queue,
        SafetyMode safetyMode,
        CancellationToken ct,
        Action<AgentJobSnapshot>? onJobUpdated = null)
    {
        var obs = new StringBuilder();
        while (queue.Count > 0)
        {
            var call = queue.Dequeue();

            // update_plan is a job-runner primitive: the model revises its visible plan mid-run.
            if (call.ToolName.Equals(CanonicalTools.UpdatePlan, StringComparison.OrdinalIgnoreCase))
            {
                var newPlan = TryParsePlanSteps(call.ArgumentsJson);
                if (newPlan is { Count: > 0 } && onJobUpdated is not null)
                {
                    var updated = job with { Plan = newPlan, UpdatedAt = DateTimeOffset.UtcNow };
                    job = updated;
                    onJobUpdated(updated);
                    citations.Add(new AgentCitation(CanonicalTools.UpdatePlan, $"Plan updated to {newPlan.Count} step(s)."));
                    obs.AppendLine($"[Tool update_plan (OK)]: Plan updated to {newPlan.Count} step(s).");
                    continue;
                }
                obs.AppendLine("[Tool update_plan (ERR)]: invalid or empty steps payload.");
                continue;
            }

            var res = await _tools.ExecuteAsync(call, safetyMode, jobId: job.JobId, ct: ct);
            if (res.PendingApproval)
            {
                if (obs.Length > 0) messages.Add(new ChatMessage("system", obs.ToString().Trim()));
                return new DrainResult(true, res.ApprovalId, call.ToolName);
            }
            citations.Add(new AgentCitation(call.ToolName, res.Output));
            obs.AppendLine($"[Tool {call.ToolName} ({(res.Success ? "OK" : "ERR")})]: {res.Output}");
        }
        if (obs.Length > 0) messages.Add(new ChatMessage("system", obs.ToString().Trim()));
        return new DrainResult(false, null, null);
    }

    private async Task<AgentJobSnapshot> FinalizeJobAsync(
        AgentJobSnapshot job,
        string workspace,
        StringBuilder finalReply,
        List<AgentCitation> citations)
    {
        var finalSummary = finalReply.Length > 0 ? finalReply.ToString().Trim() : "Completed background job.";
        _workspaces.AppendReport(workspace, finalSummary);
        try
        {
            var outputMd = Path.Combine(workspace, "output", "summary.md");
            File.WriteAllText(outputMd, $"# {job.Title}\n\n**Goal:** {job.Goal}\n\n## Result\n\n{finalSummary}\n");
        }
        catch { }
        job = job with
        {
            Status = AgentJobStatus.Completed,
            Plan =
            [
                new AgentPlanStep("Analyze goal & workspace context", "done"),
                new AgentPlanStep("Execute required tools", "done"),
                new AgentPlanStep("Write verified deliverable report", "done")
            ],
            Summary = finalSummary,
            OutputFiles = _workspaces.ListOutputFiles(workspace),
            Citations = citations,
            PendingApprovalId = null,
            ConversationStateJson = null,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        PersistAndNotify(job);
        _oneBrain.IngestJobReport(job);
        return job;
    }

    /// <summary>Resumes a durably suspended job (even after an app restart) once the user approves or cancels.</summary>
    public async Task<AgentJobSnapshot?> ResolveApprovalAsync(
        ApprovalDecision decision,
        SafetyMode safetyMode,
        CancellationToken ct = default)
    {
        var pending = _db.LoadPendingApprovals().FirstOrDefault(a => a.Id == decision.ApprovalId);
        if (pending is null) return null;

        // Exactly one approving surface may win: a second click (notch + Work Shelf) deletes 0 rows
        // and must not execute the approved tool a second time.
        if (_db.DeletePendingApproval(pending.Id) != 1)
            return pending.JobId is null ? null : _db.LoadJobs().FirstOrDefault(j => j.JobId == pending.JobId);
        try { ApprovalResolved?.Invoke(this, pending.Id); } catch { }
        var job = pending.JobId is not null
            ? _db.LoadJobs().FirstOrDefault(j => j.JobId == pending.JobId)
            : null;

        if (decision.Kind == ApprovalDecisionKind.Cancel)
        {
            if (job is not null)
            {
                job = job with
                {
                    Status = AgentJobStatus.Cancelled,
                    PendingApprovalId = null,
                    Summary = $"Cancelled by user at tool '{pending.ToolName}'.",
                    ConversationStateJson = null,
                    UpdatedAt = DateTimeOffset.UtcNow
                };
                _workspaces.AppendReport(job.WorkspacePath, job.Summary);
                PersistAndNotify(job);
            }
            else
            {
                // Live voice/typed turn: let the model see the refusal and answer instead of ending silently.
                await _oneBrain.ResumeAfterApprovalAsync(pending,
                    new ToolExecutionResult(pending.Id, pending.ToolName, false,
                        "The user declined this action. Do not retry it; ask how they would like to proceed."), ct);
            }
            return job;
        }

        var args = decision.Kind == ApprovalDecisionKind.ApproveWithEditedArgs && !string.IsNullOrWhiteSpace(decision.EditedArgumentsJson)
            ? decision.EditedArgumentsJson
            : pending.ArgumentsJson;

        // Full agent-loop resume when a conversation checkpoint was persisted.
        var state = TryDeserializeState(job?.ConversationStateJson);
        if (job is not null && state is not null)
        {
            try
            {
                return await ResumeJobFromCheckpointAsync(job, state, pending, args, safetyMode, ct);
            }
            catch (Exception ex)
            {
                return FailJob(LatestJob(job), job.WorkspacePath, ex, ct);
            }
        }

        // Legacy path for jobs suspended before checkpoints existed: run just the approved tool.
        if (job is null)
        {
            // A live turn's approval row is only valid while that exact turn is still paused. A superseded
            // or mismatched row must never execute its tool against a newer turn's state.
            if (!_oneBrain.IsApprovalPendingFor(pending.Id))
                return null;
            // Live voice/typed turn: the approved tool runs once, then OneBrain continues the ReAct loop
            // (the approved result goes back to the model, which can answer or call further tools).
            var voiceRes = await ExecuteApprovedToolAsync(pending, args, safetyMode, ct);
            await _oneBrain.ResumeAfterApprovalAsync(pending, voiceRes, ct);
            return null;
        }

        var res = await ExecuteApprovedToolAsync(pending, args, safetyMode, ct);

        if (job is not null)
        {
            var citations = job.Citations.Append(new AgentCitation(pending.ToolName, res.Output)).ToList();
            job = job with
            {
                Status = res.Success ? AgentJobStatus.Completed : AgentJobStatus.Failed,
                PendingApprovalId = null,
                Summary = res.Output,
                Plan =
                [
                    new AgentPlanStep("Analyze goal & workspace context", "done"),
                    new AgentPlanStep("Execute required tools", res.Success ? "done" : "failed"),
                    new AgentPlanStep("Write verified deliverable report", res.Success ? "done" : "skipped")
                ],
                OutputFiles = _workspaces.ListOutputFiles(job.WorkspacePath),
                Citations = citations,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _workspaces.AppendReport(job.WorkspacePath, $"Resumed `{pending.ToolName}` → {res.Output}");
            PersistAndNotify(job);
            _oneBrain.IngestJobReport(job);
        }
        return job;
    }

    /// <summary>
    /// Resumes a checkpointed job: executes the approved tool, drains calls queued behind it,
    /// then continues the agent loop for the remaining rounds.
    /// </summary>
    private async Task<AgentJobSnapshot> ResumeJobFromCheckpointAsync(
        AgentJobSnapshot job,
        JobConversationState state,
        ApprovalRequest pending,
        string args,
        SafetyMode safetyMode,
        CancellationToken ct)
    {
        var profile = _db.LoadProfiles().FirstOrDefault(p =>
            string.Equals(p.Id, state.ProfileId, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            job = job with
            {
                Status = AgentJobStatus.Failed,
                PendingApprovalId = null,
                Summary = $"Cannot resume: profile '{state.ProfileId}' is no longer configured.",
                ConversationStateJson = null,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            PersistAndNotify(job);
            return job;
        }

        job = job with
        {
            Status = AgentJobStatus.Running,
            PendingApprovalId = null,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        PersistAndNotify(job);

        var messages = state.Messages;
        var citations = job.Citations.ToList();
        var finalReply = new StringBuilder(state.FinalReply);

        // Execute the approved tool, then drain any calls that were queued behind it.
        var approvedResult = await ExecuteApprovedToolAsync(pending, args, safetyMode, ct);
        citations.Add(new AgentCitation(pending.ToolName, approvedResult.Output));
        messages.Add(new ChatMessage("system",
            $"[Tool {pending.ToolName} ({(approvedResult.Success ? "OK" : "ERR")})]: {approvedResult.Output}"));

        var queue = new Queue<ToolCallRequest>(state.PendingCalls);
        var drain = await DrainCallQueueAsync(job, messages, citations, queue, safetyMode, ct, j =>
        {
            job = j;
            PersistAndNotify(j);
        });
        if (drain.Suspended)
        {
            var newState = new JobConversationState(profile.Id, messages, state.NextRound, queue.ToList(), finalReply.ToString());
            job = job with
            {
                Status = AgentJobStatus.WaitingForApproval,
                PendingApprovalId = drain.ApprovalId,
                Summary = $"Paused awaiting approval for '{drain.ToolName}'.",
                Citations = citations,
                ConversationStateJson = JsonSerializer.Serialize(newState),
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _workspaces.AppendReport(job.WorkspacePath, $"Paused for approval `{drain.ApprovalId}` on `{drain.ToolName}`.");
            PersistAndNotify(job);
            return job;
        }

        // Continue the agent loop for the remaining rounds.
        return await RunAgentRoundsAsync(job, job.WorkspacePath, profile, messages, citations, finalReply, safetyMode, state.NextRound, ct);
    }

    private static JobConversationState? TryDeserializeState(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<JobConversationState>(json); }
        catch { return null; }
    }

    /// <summary>Runs one user-approved tool; an exception becomes a failed result so the job still reaches a terminal state.</summary>
    private async Task<ToolExecutionResult> ExecuteApprovedToolAsync(
        ApprovalRequest pending,
        string args,
        SafetyMode safetyMode,
        CancellationToken ct)
    {
        try
        {
            return await _tools.ExecuteAsync(
                new ToolCallRequest(pending.Id, pending.ToolName, args, "approval_resume"),
                safetyMode,
                preApproved: true,
                jobId: pending.JobId,
                ct: ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new ToolExecutionResult(pending.Id, pending.ToolName, false, $"Approved tool failed: {ex.Message}");
        }
    }

    private AgentJobSnapshot LatestJob(AgentJobSnapshot job) =>
        _db.LoadJobs().FirstOrDefault(j => j.JobId == job.JobId) ?? job;

    /// <summary>Terminal state for a job whose loop escaped with an exception (timeout, I/O error, throwing tool).</summary>
    private AgentJobSnapshot FailJob(AgentJobSnapshot job, string workspace, Exception ex, CancellationToken ct)
    {
        var aborted = ex is OperationCanceledException;
        var cancelled = aborted && ct.IsCancellationRequested;
        job = job with
        {
            Status = cancelled ? AgentJobStatus.Cancelled : AgentJobStatus.Failed,
            Summary = cancelled
                ? "Cancelled."
                : aborted
                    ? "The model request timed out or was aborted before the job finished."
                    : $"Job failed: {ex.Message}",
            PendingApprovalId = null,
            ConversationStateJson = null,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        try { _workspaces.AppendReport(workspace, job.Summary); } catch { }
        PersistAndNotify(job);
        return job;
    }

    /// <summary>Startup sweep: a crash or forced kill can leave jobs persisted as Running, where they would count toward the active-job limit forever.</summary>
    public int MarkInterruptedJobsAsFailed()
    {
        var stale = _db.FailJobsInStatus(AgentJobStatus.Running, "Interrupted by an app restart before it completed.");
        foreach (var job in stale) JobUpdated?.Invoke(this, job);
        return stale.Count;
    }

    private static List<AgentPlanStep>? TryParsePlanSteps(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            if (!doc.RootElement.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array)
                return null;
            var list = new List<AgentPlanStep>();
            foreach (var s in steps.EnumerateArray())
            {
                var title = s.TryGetProperty("title", out var t) ? t.GetString() : null;
                if (string.IsNullOrWhiteSpace(title)) continue;
                var status = s.TryGetProperty("status", out var st) ? st.GetString() : null;
                list.Add(new AgentPlanStep(title.Trim(),
                    status is "done" or "in_progress" ? status : "pending"));
            }
            return list;
        }
        catch { return null; }
    }

    private int CountActiveJobs() =>
        _db.LoadJobs().Count(j => j.Status is AgentJobStatus.Running or AgentJobStatus.Queued or AgentJobStatus.WaitingForApproval);

    private void PersistAndNotify(AgentJobSnapshot job)
    {
        _db.SaveJob(job);
        JobUpdated?.Invoke(this, job);
    }
}
