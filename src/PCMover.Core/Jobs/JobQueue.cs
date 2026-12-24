using PCMover.Core.Packaging;
using PCMover.Core.Progress;
using PCMover.Core.Safety;

namespace PCMover.Core.Jobs;

/// <summary>What a job may do while it runs: report bytes, change its phase, see its cancellation.</summary>
public sealed class JobContext
{
    private readonly ProgressTracker _tracker;

    internal JobContext(string name, ProgressTracker tracker, CancellationToken token)
    {
        Name = name;
        _tracker = tracker;
        CancellationToken = token;
    }

    public string Name { get; }
    public CancellationToken CancellationToken { get; }

    public void Phase(string phase) => _tracker.SetPhase(Name, phase);
    public void Total(long bytes) => _tracker.SetTotal(Name, bytes);
    public void Done(long bytes) => _tracker.AddDone(Name, bytes);
}

public sealed record JobItem<T>(string Name, long EstimatedBytes, T Payload);

/// <summary>Queue, progress and report know a job by its name only, so no two jobs of a run may share one.</summary>
public static class JobNames
{
    /// <summary>
    /// Two packages may carry the same program name: the second one becomes "Foo (2)". The order stays. Names that give the
    /// same folder ("A:B" and "A?B") count as the same, because log and backup are named after the job.
    /// </summary>
    public static List<JobItem<T>> MakeUnique<T>(IReadOnlyList<JobItem<T>> items)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // A name that another package really has is not given to a second one.
        var given = items.Select(i => PackageWriter.SafeFolderName(i.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<JobItem<T>>(items.Count);
        foreach (var item in items)
        {
            var name = item.Name;
            for (var number = 2; !used.Add(PackageWriter.SafeFolderName(name)); number++)
            {
                name = $"{item.Name} ({number})";
                if (given.Contains(PackageWriter.SafeFolderName(name)))
                {
                    name = item.Name;
                }
            }
            result.Add(item with { Name = name });
        }
        return result;
    }
}

public sealed record JobResult(string Name, JobState State, string? Error, TimeSpan Duration);

/// <summary>
/// Runs jobs with a fixed degree of parallelism. Every job can be canceled on its own; the error of one job
/// does not stop the others. Progress is pushed to <see cref="IProgress{T}"/> at a fixed interval, so the UI thread
/// never waits for the work.
/// </summary>
public sealed class JobQueue<T>
{
    private readonly Dictionary<string, CancellationTokenSource> _jobTokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();
    private int _running;

    public JobQueue(int parallelism, TimeProvider? time = null)
    {
        Parallelism = Math.Clamp(parallelism, 1, 16);
        Tracker = new ProgressTracker(time);
    }

    public int Parallelism { get; }
    public ProgressTracker Tracker { get; }

    /// <summary>Highest number of jobs that ran at the same time (for the parallel check).</summary>
    public int MaxConcurrency { get; private set; }

    public static int DefaultParallelism => Math.Clamp(Environment.ProcessorCount, 1, 4);

    public void Cancel(string name)
    {
        lock (_lock)
        {
            if (_jobTokens.TryGetValue(name, out var cts))
            {
                cts.Cancel();
            }
        }
    }

    public async Task<IReadOnlyList<JobResult>> RunAsync(
        IReadOnlyList<JobItem<T>> items,
        Func<T, JobContext, Task> work,
        IProgress<QueueProgress>? progress,
        CancellationToken cancellationToken,
        TimeSpan? reportInterval = null)
    {
        foreach (var item in items)
        {
            Tracker.AddJob(item.Name, item.EstimatedBytes);
            lock (_lock)
            {
                _jobTokens[item.Name] = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            }
        }
        progress?.Report(Tracker.Snapshot());

        using var reporterStop = new CancellationTokenSource();
        var reporter = progress is null
            ? Task.CompletedTask
            : ReportLoopAsync(progress, reportInterval ?? TimeSpan.FromMilliseconds(150), reporterStop.Token);

        using var gate = new SemaphoreSlim(Parallelism);
        var tasks = items.Select(item => RunOneAsync(item, work, gate)).ToList();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        reporterStop.Cancel();
        await reporter.ConfigureAwait(false);
        progress?.Report(Tracker.Snapshot());

        lock (_lock)
        {
            foreach (var cts in _jobTokens.Values)
            {
                cts.Dispose();
            }
            _jobTokens.Clear();
        }
        return results;
    }

    private async Task<JobResult> RunOneAsync(JobItem<T> item, Func<T, JobContext, Task> work, SemaphoreSlim gate)
    {
        CancellationToken token;
        lock (_lock)
        {
            token = _jobTokens[item.Name].Token;
        }
        var started = DateTime.UtcNow;
        try
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Tracker.SetState(item.Name, JobState.Canceled);
            return new JobResult(item.Name, JobState.Canceled, null, TimeSpan.Zero);
        }

        var now = Interlocked.Increment(ref _running);
        lock (_lock)
        {
            MaxConcurrency = Math.Max(MaxConcurrency, now);
        }
        started = DateTime.UtcNow;
        Tracker.SetState(item.Name, JobState.Running);
        try
        {
            // Leave the caller's thread at once, so a synchronous job never blocks the UI thread.
            await Task.Run(() => work(item.Payload, new JobContext(item.Name, Tracker, token)), token).ConfigureAwait(false);
            Tracker.SetState(item.Name, JobState.Completed);
            return new JobResult(item.Name, JobState.Completed, null, DateTime.UtcNow - started);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Tracker.SetState(item.Name, JobState.Canceled);
            return new JobResult(item.Name, JobState.Canceled, null, DateTime.UtcNow - started);
        }
        catch (Exception ex)
        {
            // It may quote the package, e.g. a path.
            var message = ReportText.OneLine(ex.Message);
            Tracker.SetState(item.Name, JobState.Failed, message);
            return new JobResult(item.Name, JobState.Failed, message, DateTime.UtcNow - started);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
            gate.Release();
        }
    }

    private async Task ReportLoopAsync(IProgress<QueueProgress> progress, TimeSpan interval, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
            {
                progress.Report(Tracker.Snapshot());
            }
        }
        catch (OperationCanceledException)
        {
            // Queue finished.
        }
    }
}
