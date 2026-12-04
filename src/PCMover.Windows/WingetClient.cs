using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Windows;

/// <summary>Calls winget.exe. All installs use exact IDs from the winget source (threat T8).</summary>
public static class WingetClient
{
    // winget exit codes that mean "the package is there now".
    private const int AlreadyInstalled = unchecked((int)0x8A150061);
    private const int NoApplicableUpdate = unchecked((int)0x8A15002B);

    public static string? FindExecutable()
    {
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps"));
        foreach (var folder in paths)
        {
            var candidate = Path.Combine(folder.Trim('"'), "winget.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    public static async Task<List<WingetEntry>> ListInstalledAsync(CancellationToken cancellationToken)
    {
        var exe = FindExecutable();
        if (exe is null)
        {
            return [];
        }
        try
        {
            var result = await ProcessRunner.RunAsync(exe,
                ["list", "--source", "winget", "--accept-source-agreements", "--disable-interactivity"],
                cancellationToken, TimeSpan.FromMinutes(3)).ConfigureAwait(false);
            return WingetListParser.Parse(result.Output);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return [];
        }
    }

    public static async Task<(bool Ok, string Message)> InstallAsync(string wingetId, bool force, CancellationToken cancellationToken)
    {
        var exe = FindExecutable();
        if (exe is null)
        {
            return (false, "winget ist auf diesem PC nicht installiert");
        }
        var arguments = CommandGuard.WingetInstallArguments(wingetId).ToList();
        if (force)
        {
            arguments.Add("--force");
        }
        var result = await ProcessRunner.RunAsync(exe, arguments, cancellationToken, TimeSpan.FromMinutes(20)).ConfigureAwait(false);
        var ok = result.ExitCode is 0 or AlreadyInstalled or NoApplicableUpdate;
        var lastLine = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
        return (ok, ok ? $"winget: {wingetId} installiert" : $"winget-Fehler 0x{result.ExitCode:X8}: {lastLine}");
    }
}
