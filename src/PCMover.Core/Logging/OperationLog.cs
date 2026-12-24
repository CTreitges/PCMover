using System.Globalization;
using PCMover.Core.Safety;

namespace PCMover.Core.Logging;

public enum LogEvent
{
    Copied,
    Skipped,
    Blocked,
    Failed,
    Info,
}

/// <summary>
/// One line per event, thread-safe. Lines name paths, sizes and counts only, never file or registry content
/// (threat T7). Every component is logged exactly once: a second entry for the same subject is ignored.
/// </summary>
public sealed class OperationLog : IDisposable
{
    private readonly Lock _lock = new();
    private readonly StreamWriter? _writer;
    private readonly HashSet<string> _subjects = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _lines = [];

    public OperationLog(string? filePath)
    {
        if (filePath is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
            _writer = new StreamWriter(filePath, append: true) { AutoFlush = true };
        }
    }

    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lock)
            {
                return [.. _lines];
            }
        }
    }

    public int Count(LogEvent kind)
    {
        var tag = $" {kind.ToString().ToUpperInvariant()} ";
        lock (_lock)
        {
            return _lines.Count(l => l.Contains(tag, StringComparison.Ordinal));
        }
    }

    /// <summary>Writes the event unless the subject was already logged. Returns false for a duplicate.</summary>
    public bool Write(LogEvent kind, string subject, string? detail = null, long? bytes = null)
    {
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{DateTimeOffset.Now:yyyy-MM-ddTHH:mm:ss} {kind.ToString().ToUpperInvariant()} {subject}{(bytes is null ? "" : $" ({bytes} Bytes)")}{(detail is null ? "" : $" — {detail}")}");
        lock (_lock)
        {
            if (kind != LogEvent.Info && !_subjects.Add(subject))
            {
                return false;
            }
            line = ReportText.OneLine(line);
            _lines.Add(line);
            _writer?.WriteLine(line);
            return true;
        }
    }

    public void Dispose() => _writer?.Dispose();
}
