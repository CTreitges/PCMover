using System.Collections.Concurrent;
using PCMover.Core.Jobs;
using PCMover.Core.Progress;

namespace PCMover.Core.Tests;

public class QueueTests
{
    /// <summary>Collects every snapshot synchronously (Progress&lt;T&gt; would post to the thread pool).</summary>
    private sealed class Recorder : IProgress<QueueProgress>
    {
        public ConcurrentQueue<QueueProgress> Snapshots { get; } = new();
        public void Report(QueueProgress value) => Snapshots.Enqueue(value);
    }

    private static List<JobItem<int>> Jobs(int count, long bytes = 10_000_000) =>
        Enumerable.Range(1, count).Select(i => new JobItem<int>($"Programm {i}", bytes, i)).ToList();

    private static async Task Work(int index, JobContext context)
    {
        context.Phase("Kopieren");
        for (var step = 0; step < 10; step++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            await Task.Delay(5 + index % 3, context.CancellationToken);
            context.Done(1_000_000);
        }
    }

    [Fact]
    public async Task TwoJobsOfOneNameKeepTheirOwnStateAndCancel()
    {
        string[] names = ["Foo", "foo", "Bar", "Foo (2)", "Foo"];
        var items = JobNames.MakeUnique([.. names.Select((name, index) => new JobItem<int>(name, 1, index))]);

        Assert.Equal(["Foo", "foo (3)", "Bar", "Foo (2)", "Foo (4)"], items.Select(i => i.Name));
        Assert.Equal([0, 1, 2, 3, 4], items.Select(i => i.Payload));

        var queue = new JobQueue<int>(5);
        var recorder = new Recorder();
        var results = await queue.RunAsync(items, (index, ctx) =>
        {
            if (index == 1)
            {
                queue.Cancel(ctx.Name);
                ctx.CancellationToken.ThrowIfCancellationRequested();
            }
            return index == 4 ? throw new IOException("Datei gesperrt") : Task.CompletedTask;
        }, recorder, CancellationToken.None);

        JobState[] expected = [JobState.Completed, JobState.Canceled, JobState.Completed, JobState.Completed, JobState.Failed];
        Assert.Equal(expected, results.Select(r => r.State));
        Assert.Equal(expected, recorder.Snapshots.Last().Jobs.Select(j => j.State));
    }

    // Log and backup are named after the job.
    [Fact]
    public void NoTwoJobsShareAFolder()
    {
        string[] names = ["A:B", "A?B", "Foo", "Foo.", "Foo "];
        var folders = JobNames.MakeUnique([.. names.Select(name => new JobItem<int>(name, 1, 0))]).Select(i => PCMover.Core.Packaging.PackageWriter.SafeFolderName(i.Name)).ToList();
        Assert.Equal(folders.Count, folders.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task ThirtyProgramsRunInParallelAndProgressIsMonotonic()
    {
        var queue = new JobQueue<int>(4);
        var recorder = new Recorder();
        var results = await queue.RunAsync(Jobs(30), Work, recorder, CancellationToken.None, TimeSpan.FromMilliseconds(5));

        Assert.Equal(30, results.Count);
        Assert.All(results, r => Assert.Equal(JobState.Completed, r.State));
        Assert.Equal(4, queue.MaxConcurrency);

        var overall = recorder.Snapshots.Select(s => s.Percent).ToList();
        Assert.True(overall.Count > 5, $"nur {overall.Count} Meldungen");
        for (var i = 1; i < overall.Count; i++)
        {
            Assert.True(overall[i] >= overall[i - 1], $"Fortschritt ging zurück: {overall[i - 1]} → {overall[i]}");
        }
        Assert.Equal(100, overall[^1]);
        Assert.All(overall.Take(overall.Count - 1), p => Assert.True(p <= 100));

        var perJob = recorder.Snapshots.SelectMany(s => s.Jobs).GroupBy(j => j.Name);
        foreach (var job in perJob)
        {
            var values = job.Select(j => j.Percent).ToList();
            for (var i = 1; i < values.Count; i++)
            {
                Assert.True(values[i] >= values[i - 1], $"{job.Key}: {values[i - 1]} → {values[i]}");
            }
        }
    }

    [Fact]
    public async Task CancelingOneJobLeavesTheOthersRunning()
    {
        var queue = new JobQueue<int>(3);
        var gate = new TaskCompletionSource();
        async Task SlowWork(int index, JobContext context)
        {
            if (index == 2)
            {
                gate.TrySetResult();
                await Task.Delay(Timeout.Infinite, context.CancellationToken);
            }
            await Work(index, context);
        }
        var run = queue.RunAsync(Jobs(3), SlowWork, null, CancellationToken.None);
        await gate.Task;
        queue.Cancel("Programm 2");
        var results = await run;

        Assert.Equal(JobState.Canceled, results.Single(r => r.Name == "Programm 2").State);
        Assert.Equal(2, results.Count(r => r.State == JobState.Completed));
        Assert.Equal(100, queue.Tracker.Snapshot().Percent);
    }

    [Fact]
    public async Task ErrorInOneJobDoesNotStopTheOthers()
    {
        var queue = new JobQueue<int>(2);
        Task Failing(int index, JobContext context) =>
            index == 1 ? throw new IOException("Datei gesperrt") : Work(index, context);
        var results = await queue.RunAsync(Jobs(4), Failing, null, CancellationToken.None);

        var failed = Assert.Single(results, r => r.State == JobState.Failed);
        Assert.Equal("Datei gesperrt", failed.Error);
        Assert.Equal(3, results.Count(r => r.State == JobState.Completed));
    }

    [Fact]
    public async Task CancelingTheQueueCancelsWaitingJobs()
    {
        using var cts = new CancellationTokenSource();
        var queue = new JobQueue<int>(1);
        async Task FirstCancels(int index, JobContext context)
        {
            if (index == 1)
            {
                await cts.CancelAsync();
            }
            await Work(index, context);
        }
        var results = await queue.RunAsync(Jobs(3), FirstCancels, null, cts.Token);
        Assert.All(results, r => Assert.Equal(JobState.Canceled, r.State));
    }

    [Fact]
    public void FileBytesAloneNeverReachHundred()
    {
        var tracker = new ProgressTracker();
        tracker.AddJob("A", 1000);
        tracker.SetState("A", JobState.Running);
        tracker.AddDone("A", 5000);
        var snapshot = tracker.Snapshot();
        Assert.True(snapshot.Percent < 100);
        Assert.True(snapshot.Jobs[0].Percent < 100);
        tracker.SetState("A", JobState.Completed);
        Assert.Equal(100, tracker.Snapshot().Percent);
    }

    [Fact]
    public void RaisingTheTotalDoesNotMoveTheBarBack()
    {
        var tracker = new ProgressTracker();
        tracker.AddJob("A", 1_000_000);
        tracker.SetState("A", JobState.Running);
        tracker.AddDone("A", 900_000);
        var before = tracker.Snapshot().Percent;
        tracker.SetTotal("A", 50_000_000);
        Assert.True(tracker.Snapshot().Percent >= before);
    }

    [Fact]
    public void RemainingTimeAppearsOnceThereIsProgress()
    {
        var time = new ManualTime();
        var tracker = new ProgressTracker(time);
        tracker.AddJob("A", 10_000_000);
        tracker.SetState("A", JobState.Running);
        time.Advance(TimeSpan.FromSeconds(10));
        tracker.AddDone("A", 5_000_000);
        var snapshot = tracker.Snapshot();
        Assert.NotNull(snapshot.Remaining);
        Assert.InRange(snapshot.Remaining!.Value.TotalSeconds, 8, 14);
    }

    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }
}
