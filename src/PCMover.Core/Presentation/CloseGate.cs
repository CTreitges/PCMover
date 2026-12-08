namespace PCMover.Core.Presentation;

public enum CloseDecision
{
    Close,
    Ask,
    Wait,
}

/// <summary>
/// Closing the main window while an export or import runs: ask once; after "Ja" the runs are canceled and the window
/// stays open until every run has ended (each run finishes its jobs, logs and report), then it closes. Closing at
/// once would end the process and kill the jobs in the middle of writing (review t2-1).
/// </summary>
public sealed class CloseGate
{
    private bool _confirmed;
    private bool _closeSent;

    public CloseDecision OnClosing(bool busy) =>
        !busy ? CloseDecision.Close : _confirmed ? CloseDecision.Wait : CloseDecision.Ask;

    /// <summary>The user answered "Ja": close now if nothing runs any more, otherwise wait for the runs.</summary>
    public CloseDecision Confirm(bool busy)
    {
        _confirmed = true;
        return busy ? CloseDecision.Wait : CloseDecision.Close;
    }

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
