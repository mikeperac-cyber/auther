using System.Diagnostics;
using Auther.Contracts;
using Auther.Core.Storage;

namespace Auther.Agents;

/// <summary>
/// Recurring routine scheduler with wake-gate semantics: missed runs during system sleep
/// coalesce into a single due trigger rather than stampeding.
/// </summary>
public sealed class RoutineScheduler : IDisposable
{
    private readonly AutherDatabase _db;
    private readonly Timer? _timer;
    private readonly Func<AgentRoutine, Task>? _onRoutineDue;
    private int _tickRunning;
    private int _tickPending;

    /// <summary>
    /// Raised when a due routine's callback throws (that routine keeps its NextRunAt and is retried on the
    /// next tick; the remaining routines still run) or when a timer tick itself fails, in which case the
    /// routine is null.
    /// </summary>
    public event Action<AgentRoutine?, Exception>? RoutineFailed;

    public RoutineScheduler(AutherDatabase db, Func<AgentRoutine, Task>? onRoutineDue = null, bool autoStart = false)
    {
        _db = db;
        _onRoutineDue = onRoutineDue;
        if (autoStart)
            _timer = new Timer(_ => _ = TickFromTimerAsync(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30));
    }

    public AgentRoutine CreateRoutine(string name, string goalPrompt, string cadence, int intervalMinutes = 60, string? timeOfDay = null)
    {
        var now = DateTimeOffset.UtcNow;
        var routine = new AgentRoutine(
            RoutineId: $"rt-{Guid.NewGuid().ToString("N")[..8]}",
            Name: name,
            GoalPrompt: goalPrompt,
            Cadence: cadence,
            IntervalMinutes: Math.Max(1, intervalMinutes),
            TimeOfDay: timeOfDay,
            Enabled: true,
            LastRunAt: null,
            NextRunAt: ComputeNextRun(now, cadence, intervalMinutes, timeOfDay));
        _db.SaveRoutine(routine);
        return routine;
    }

    public IReadOnlyList<AgentRoutine> FindDueRoutines(DateTimeOffset now) =>
        _db.LoadRoutines().Where(r => r.Enabled && r.NextRunAt <= now).ToList();

    /// <summary>
    /// Timer-driven ticks must never overlap: a slow routine callback (e.g. StartJobAsync waiting
    /// on an LLM stream) would otherwise let a second tick observe the same due routines before
    /// NextRunAt is persisted, double-firing them. Overlapping calls coalesce into one follow-up run.
    /// </summary>
    public async Task<int> TickAsync(DateTimeOffset now)
    {
        if (Interlocked.CompareExchange(ref _tickRunning, 1, 0) != 0)
        {
            Interlocked.Exchange(ref _tickPending, 1);
            return 0;
        }
        try
        {
            var total = 0;
            while (true)
            {
                Interlocked.Exchange(ref _tickPending, 0);
                total += await TickCoreAsync(now);
                if (Interlocked.CompareExchange(ref _tickPending, 0, 0) != 1) break;
            }
            return total;
        }
        finally
        {
            Volatile.Write(ref _tickRunning, 0);
        }
    }

    private async Task<int> TickCoreAsync(DateTimeOffset now)
    {
        var fired = 0;
        foreach (var r in FindDueRoutines(now))
        {
            try
            {
                if (_onRoutineDue is not null)
                    await _onRoutineDue(r);
            }
            catch (Exception ex)
            {
                // The routine keeps its NextRunAt so the next tick retries it; the remaining routines still run.
                ReportFailure(r, ex);
                continue;
            }

            // Advance NextRunAt only once the callback has at least enqueued its job, from 'now'
            // (wake-gate coalescing: never fires multiple missed catch-ups).
            _db.SaveRoutine(r with
            {
                LastRunAt = now,
                NextRunAt = ComputeNextRun(now, r.Cadence, r.IntervalMinutes, r.TimeOfDay)
            });
            fired++;
        }
        return fired;
    }

    private async Task TickFromTimerAsync()
    {
        try { await TickAsync(DateTimeOffset.UtcNow); }
        catch (Exception ex) { ReportFailure(null, ex); }
    }

    private void ReportFailure(AgentRoutine? routine, Exception ex)
    {
        Debug.WriteLine($"RoutineScheduler: {(routine is null ? "tick" : $"routine '{routine.Name}'")} failed: {ex.Message}");
        try { RoutineFailed?.Invoke(routine, ex); } catch { }
    }

    /// <summary>
    /// Next due instant for a cadence. "daily"/"weekly" routines with a TimeOfDay fire at the next local
    /// occurrence of that time (weekly: the same weekday next week); everything else is relative to now.
    /// </summary>
    public static DateTimeOffset ComputeNextRun(DateTimeOffset from, string cadence, int intervalMinutes, string? timeOfDay = null) =>
        cadence.ToLowerInvariant() switch
        {
            "daily" => NextLocalOccurrence(from, timeOfDay, 0) ?? from.AddDays(1),
            "weekly" => NextLocalOccurrence(from, timeOfDay, 7) ?? from.AddDays(7),
            _ => from.AddMinutes(Math.Max(1, intervalMinutes))
        };

    /// <summary>Next local occurrence of an HH:mm time-of-day no sooner than minDays whole days after from.</summary>
    private static DateTimeOffset? NextLocalOccurrence(DateTimeOffset from, string? timeOfDay, int minDays)
    {
        if (string.IsNullOrWhiteSpace(timeOfDay)) return null;
        if (!TimeSpan.TryParse(timeOfDay.Trim(), out var time))
        {
            if (!DateTime.TryParse(timeOfDay, out var parsed)) return null;
            time = parsed.TimeOfDay;
        }
        var local = from.LocalDateTime;
        var candidate = local.Date.AddDays(minDays) + time;
        if (candidate <= local) candidate = candidate.AddDays(1);
        return new DateTimeOffset(candidate);
    }

    public void Dispose() => _timer?.Dispose();
}
