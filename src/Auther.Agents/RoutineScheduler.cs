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

    public RoutineScheduler(AutherDatabase db, Func<AgentRoutine, Task>? onRoutineDue = null, bool autoStart = false)
    {
        _db = db;
        _onRoutineDue = onRoutineDue;
        if (autoStart)
            _timer = new Timer(_ => _ = TickAsync(DateTimeOffset.UtcNow), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30));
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
            NextRunAt: ComputeNextRun(now, cadence, intervalMinutes));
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
        var due = FindDueRoutines(now);
        foreach (var r in due)
        {
            // Advance NextRunAt from 'now' (wake-gate coalescing: never fires multiple missed catch-ups)
            var updated = r with
            {
                LastRunAt = now,
                NextRunAt = ComputeNextRun(now, r.Cadence, r.IntervalMinutes)
            };
            _db.SaveRoutine(updated);
            if (_onRoutineDue is not null)
                await _onRoutineDue(updated);
        }
        return due.Count;
    }

    public static DateTimeOffset ComputeNextRun(DateTimeOffset from, string cadence, int intervalMinutes) =>
        cadence.ToLowerInvariant() switch
        {
            "daily" => from.AddDays(1),
            "weekly" => from.AddDays(7),
            _ => from.AddMinutes(Math.Max(1, intervalMinutes))
        };

    public void Dispose() => _timer?.Dispose();
}
