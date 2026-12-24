namespace PCMover.Windows;

/// <summary>
/// Windows' own tools by their full path. A bare name would be looked up in PCMover's own folder and in the working
/// directory before System32, so a planted sc.exe next to PCMover.exe would run with the rights of the import.
/// </summary>
public static class SystemTools
{
    public static string ServiceControl { get; } = Path.Combine(Environment.SystemDirectory, "sc.exe");

    public static string TaskScheduler { get; } = Path.Combine(Environment.SystemDirectory, "schtasks.exe");

    public static string Explorer { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
}
