namespace PCMover.Core.Presentation;

public enum CloseDecision
{
    Close,
    Ask,
    Wait,
    Ignore,
}

/// <summary>
/// Closing the main window while an export or import runs: ask once; after "Ja" the runs are canceled and the window
/// stays open until every run has ended (each run finishes its jobs, logs and report), then it closes. Closing at
/// once would end the process and kill the jobs in the middle of writing (review t2-1).
/// </summary>
public sealed class CloseGate
{
    private bool _asking;
    private bool _confirmed;
    private bool _closeSent;

    /// <summary>
    /// Close; ask (the caller shows the question); wait ("Ja" was given, the caller cancels runs started meanwhile);
    /// or ignore (the question is still open: keep the window, cancel nothing).
    /// </summary>
    public CloseDecision OnClosing(bool busy)
    {
        if (!busy)
        {
            return CloseDecision.Close;
        }
        if (_confirmed)
        {
            return CloseDecision.Wait;
        }
        if (_asking)
        {
            return CloseDecision.Ignore;
        }
        _asking = true;
        return CloseDecision.Ask;
    }

    /// <summary>The user answered "Ja": close now if nothing runs any more, otherwise wait for the runs.</summary>
    public CloseDecision Confirm(bool busy)
    {
        _asking = false;
        _confirmed = true;
        return busy ? CloseDecision.Wait : CloseDecision.Close;
    }

    /// <summary>The user answered "Nein": the window stays and the next close asks again.</summary>
    public void Declined() => _asking = false;

    /// <summary>A run has ended: true exactly once, when the window should close now.</summary>
    public bool RunEnded(bool busy)
    {
        if (!_confirmed || busy || _closeSent)
        {
            return false;
        }
        _closeSent = true;
        return true;
    }
}
