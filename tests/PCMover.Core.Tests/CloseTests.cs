using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Presentation;

namespace PCMover.Core.Tests;

/// <summary>Closing the window during a run (review t2-1): ask once, cancel, keep the window until every run ended.</summary>
public class CloseGateTests
{
    [Fact]
    public void IdleWindowClosesWithoutQuestion() =>
        Assert.Equal(CloseDecision.Close, new CloseGate().OnClosing(busy: false));

    [Fact]
    public void BusyWindowAsksFirst() =>
        Assert.Equal(CloseDecision.Ask, new CloseGate().OnClosing(busy: true));

    [Fact]
    public void AfterYesTheWindowWaitsForTheRun() =>
        Assert.Equal(CloseDecision.Wait, new CloseGate().Confirm(busy: true));

    [Fact]
    public void ClosingAgainWhileWaitingAsksNoMore()
    {
        var gate = new CloseGate();
        gate.Confirm(busy: true);
        Assert.Equal(CloseDecision.Wait, gate.OnClosing(busy: true));
    }

    [Fact]
    public void ClosesOnceWhenTheLastRunHasEnded()
    {
        var gate = new CloseGate();
        gate.Confirm(busy: true);
        Assert.False(gate.RunEnded(busy: true));   // export ended, import still runs
        Assert.True(gate.RunEnded(busy: false));   // import ended too
        Assert.False(gate.RunEnded(busy: false));  // a late second signal must not close a closed window again
        Assert.Equal(CloseDecision.Close, gate.OnClosing(busy: false));
    }

    [Fact]
    public void RunThatEndedDuringTheQuestionClosesAtOnce() =>
        Assert.Equal(CloseDecision.Close, new CloseGate().Confirm(busy: false));

    [Fact]
    public void SecondCloseWhileTheQuestionIsOpenAsksNoSecondTime()
    {
        var gate = new CloseGate();
        Assert.Equal(CloseDecision.Ask, gate.OnClosing(busy: true));
        // e.g. Task-Manager sends WM_CLOSE again: not Wait, because Wait cancels the runs and nobody said "Ja" yet.
        Assert.Equal(CloseDecision.Ignore, gate.OnClosing(busy: true));
        Assert.False(gate.RunEnded(busy: false));
    }

    [Fact]
    public void AfterNoTheNextCloseAsksAgain()
    {
        var gate = new CloseGate();
        gate.OnClosing(busy: true);
        gate.Declined();
        Assert.Equal(CloseDecision.Ask, gate.OnClosing(busy: true));
    }

    [Fact]
    public void WithoutYesARunEndDoesNotClose()
    {
        var gate = new CloseGate();
        Assert.Equal(CloseDecision.Ask, gate.OnClosing(busy: true));
        Assert.False(gate.RunEnded(busy: false));
    }
}

public class SerialPromptCancelTests
{
    [Fact]
    public async Task QuestionsWaitingBehindAnOpenDialogAreDroppedAfterCancel()
    {
        using var run = new CancellationTokenSource();
        var firstOpen = new TaskCompletionSource();
        var firstAnswer = new TaskCompletionSource<int>();
        var asked = new List<int>();
        var ask = SerialPrompt.Wrap<int, int>(n =>
        {
            lock (asked)
            {
                asked.Add(n);
            }
            if (n == 1)
            {
                firstOpen.SetResult();
                return firstAnswer.Task;
            }
            return Task.FromResult(n);
        }, () => run.Token);

        var first = Task.Run(() => ask(1));
        await firstOpen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = Task.Run(() => ask(2));   // waits behind the open dialog
        run.Cancel();                          // "Ja, abbrechen" while dialog 1 is open
        firstAnswer.SetResult(10);

        Assert.Equal(10, await first.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal([1], asked);
    }

    [Fact]
    public async Task WithoutCancelEveryQuestionIsAsked()
    {
        using var run = new CancellationTokenSource();
        var ask = SerialPrompt.Wrap<int, int>(n => Task.FromResult(n * 3), () => run.Token);
        var answers = await Task.WhenAll(ask(1), ask(2));
        Assert.Equal(new[] { 3, 6 }, answers);
    }
}

public class ReportFileTests
{
    [Fact]
    public void WritesTheReportIntoANewLogsFolder()
    {
        var root = Directory.CreateTempSubdirectory("pcmover-report-");
        try
        {
            var logs = Path.Combine(root.FullName, "logs");
            var path = ReportFile.Write(logs, "VLC: abgebrochen\n", new DateTime(2026, 12, 9, 1, 2, 3));
            Assert.Equal(Path.Combine(logs, "import_report_20261209_010203.txt"), path);
            Assert.Equal("VLC: abgebrochen\n", File.ReadAllText(path));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void EmptyReportStillLeavesAFile()
    {
        var root = Directory.CreateTempSubdirectory("pcmover-report-");
        try
        {
            var path = ReportFile.Write(root.FullName, "", new DateTime(2026, 12, 9));
            Assert.True(File.Exists(path));
            Assert.Equal("", File.ReadAllText(path));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
