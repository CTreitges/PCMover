namespace PCMover.Core.Progress;

public enum JobState
{
    Waiting,
    Running,
    Completed,
    Failed,
    Canceled,
}

/// <summary>Progress of one program in the queue.</summary>
public sealed record JobProgress(
    string Name,
    JobState State,
    string Phase,
    double Percent,
    long DoneBytes,
    long TotalBytes,
    TimeSpan? Remaining,
    string? Error);

/// <summary>Progress of the whole queue plus every job.</summary>
public sealed record QueueProgress(
    double Percent,
    TimeSpan? Remaining,
    int Running,
    int Finished,
    int Total,
    IReadOnlyList<JobProgress> Jobs);

/// <summary>
/// Byte-weighted progress that never goes backwards. Jobs report done bytes and may correct their total;
/// a finished, failed or canceled job counts as fully done, so the overall bar ends at exactly 100.
/// </summary>
public sealed class ProgressTracker
{
    // Each job gets a fixed share for the non-file steps (registry, tasks, manifest), so 100 % is only reached at the end.
    public const long StepWeightBytes = 256 * 1024;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, JobSlot> _jobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _order = [];
    private readonly TimeProvider _time;
    private readonly long _startTicks;
    private double _lastOverall;

    public ProgressTracker(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _startTicks = _time.GetTimestamp();
    }

    public void AddJob(string name, long estimatedBytes)
    {
        lock (_lock)
        {
            _jobs[name] = new JobSlot { Total = Math.Max(0, estimatedBytes) + StepWeightBytes, Start = _time.GetTimestamp() };
            _order.Add(name);
        }
    }

    public void SetState(string name, JobState state, string? error = null)
    {
        lock (_lock)
        {
            var slot = _jobs[name];
            slot.State = state;
            slot.Error = error ?? slot.Error;
            if (state == JobState.Running)
            {
                slot.Start = _time.GetTimestamp();
            }
            if (state is JobState.Completed or JobState.Failed or JobState.Canceled)
            {
                slot.Done = slot.Total;
                slot.Phase = state switch
                {
                    JobState.Completed => "Fertig",
                    JobState.Failed => "Fehler",
                    _ => "Abgebrochen",
                };
            }
        }
    }

    public void SetPhase(string name, string phase)
    {
        lock (_lock)
        {
            _jobs[name].Phase = phase;
        }
    }

    /// <summary>Corrects the job total once the real size is known; never lowers it below what is already done.</summary>
    public void SetTotal(string name, long totalBytes)
    {
        lock (_lock)
        {
            var slot = _jobs[name];
            slot.Total = Math.Max(slot.Done, Math.Max(0, totalBytes) + StepWeightBytes);
        }
    }

    public void AddDone(string name, long bytes)
    {
        lock (_lock)
        {
            var slot = _jobs[name];
            if (slot.State is JobState.Completed or JobState.Failed or JobState.Canceled)
            {
                return;
            }
            // Keep the step share for the end: file bytes alone never reach 100 %.
            slot.Done = Math.Min(slot.Total - StepWeightBytes, slot.Done + Math.Max(0, bytes));
        }
    }

    public QueueProgress Snapshot()
    {
        lock (_lock)
        {
            var now = _time.GetTimestamp();
            var jobs = new List<JobProgress>(_order.Count);
            long done = 0, total = 0;
            int running = 0, finished = 0;
            foreach (var name in _order)
            {
                var slot = _jobs[name];
                var percent = slot.Total == 0 ? 100 : 100.0 * slot.Done / slot.Total;
                slot.LastPercent = Math.Max(slot.LastPercent, percent);
                jobs.Add(new JobProgress(name, slot.State, slot.Phase, Math.Round(slot.LastPercent, 1), slot.Done, slot.Total,
                    slot.State == JobState.Running ? Remaining(slot.Start, now, slot.LastPercent) : null, slot.Error));
                done += slot.Done;
                total += slot.Total;
                if (slot.State == JobState.Running)
                {
                    running++;
                }
                if (slot.State is JobState.Completed or JobState.Failed or JobState.Canceled)
                {
                    finished++;
                }
            }
            var overall = total == 0 ? 0 : 100.0 * done / total;
            if (finished == _order.Count && _order.Count > 0)
            {
                overall = 100;
            }
            else
            {
                overall = Math.Min(overall, 99.9);
            }
            _lastOverall = Math.Max(_lastOverall, overall);
            var remaining = finished == _order.Count ? TimeSpan.Zero : Remaining(_startTicks, now, _lastOverall);
            return new QueueProgress(Math.Round(_lastOverall, 1), remaining, running, finished, _order.Count, jobs);
        }
    }

    private TimeSpan? Remaining(long startTicks, long now, double percent)
    {
        if (percent < 2 || percent >= 100)
        {
            return null;
        }
        var elapsed = _time.GetElapsedTime(startTicks, now);
        return TimeSpan.FromSeconds(Math.Round(elapsed.TotalSeconds * (100 - percent) / percent));
    }

    private sealed class JobSlot
    {
        public long Total;
        public long Done;
        public long Start;
        public double LastPercent;
        public JobState State = JobState.Waiting;
        public string Phase = "Wartet";
        public string? Error;
    }
}
