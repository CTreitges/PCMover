using System.Globalization;

namespace PCMover.Core.Logging;

/// <summary>
/// The import report as a file next to the per-program logs, so it outlives the window (closing during an import
/// shows the report only for a moment).
/// </summary>
public static class ReportFile
{
    public static string Write(string logsDirectory, string text, DateTime now)
    {
        Directory.CreateDirectory(logsDirectory);
        var path = Path.Combine(logsDirectory, $"import_report_{now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.txt");
        File.WriteAllText(path, text);
        return path;
    }
}
