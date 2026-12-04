using System.Globalization;
using PCMover.Core.Model;
using PCMover.Core.Progress;

namespace PCMover.Core.Presentation;

/// <summary>Texts and bar values the GUI shows for the queue; kept here so they are testable without Windows.</summary>
public static class ProgressText
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Bar maximum: tenths of a percent, so the bar moves smoothly for large exports.</summary>
    public const int BarMaximum = 1000;

    public static int BarValue(double percent) => (int)Math.Clamp(Math.Round(percent * 10), 0, BarMaximum);

    public static string Job(JobProgress job) => job.State switch
    {
        JobState.Waiting => "Wartet",
        JobState.Completed => "Fertig",
        JobState.Canceled => "Abgebrochen",
        JobState.Failed => $"Fehler: {job.Error ?? "unbekannt"}",
        _ => $"{job.Phase} · {Percent(job.Percent)}{Rest(job.Remaining)}",
    };

    public static string Overall(QueueProgress queue) =>
        queue.Finished == queue.Total && queue.Total > 0
            ? $"{Percent(queue.Percent)} · {queue.Total} von {queue.Total} fertig"
            : $"{Percent(queue.Percent)} · {queue.Finished} von {queue.Total} fertig, {queue.Running} laufen{Rest(queue.Remaining)}";

    public static string Size(long bytes) => bytes switch
    {
        <= 0 => "–",
        < 1024 * 1024 => string.Format(German, "{0:N0} KB", Math.Max(1, bytes / 1024)),
        < 1024L * 1024 * 1024 => string.Format(German, "{0:N1} MB", bytes / 1024.0 / 1024),
        _ => string.Format(German, "{0:N2} GB", bytes / 1024.0 / 1024 / 1024),
    };

    public static string Light(Portability rating) => rating switch
    {
        Portability.Green => "Grün",
        Portability.Yellow => "Gelb",
        _ => "Rot",
    };

    public static string Duration(TimeSpan span) =>
        span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00} h" : $"{span.Minutes}:{span.Seconds:00} min";

    private static string Percent(double percent) => string.Format(German, "{0:N0} %", Math.Floor(percent));

    private static string Rest(TimeSpan? remaining) => remaining is { } r && r > TimeSpan.Zero ? $" · noch {Duration(r)}" : "";
}
