using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Windows;

/// <summary>Calls winget.exe. All installs use exact IDs from the winget source (threat T8).</summary>
public static class WingetClient
{
    // winget exit codes that mean "the package is there now".
    private const int AlreadyInstalled = unchecked((int)0x8A150061);
    private const int NoApplicableUpdate = unchecked((int)0x8A15002B);

    // Name of the package that brings winget: "<name>_<version>_<architecture>__<ID of the publisher>".
    private const string PackageName = "Microsoft.DesktopAppInstaller_";
    private const string PackagePublisher = "__8wekyb3d8bbwe";

    public static string? FindExecutable() => FindExecutable(
        Environment.GetEnvironmentVariable("PATH") ?? "",
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));

    /// <summary>
    /// winget from its fixed places only: the alias Windows keeps for the user, or the package folder in
    /// Program Files\WindowsApps, which only Windows writes. The PATH merely says which package folder is in use (winget
    /// for all users on a server). A winget.exe in any other PATH folder could be a planted one and would run with the
    /// rights of the import. What remains: the alias folder belongs to the user, so a program that already runs with
    /// this user's rights could replace the alias.
    /// </summary>
    internal static string? FindExecutable(string path, string localAppData, string programFiles)
    {
        var packages = Path.Combine(programFiles, "WindowsApps");
        return path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(folder => Path.TrimEndingDirectorySeparator(folder.Trim('"')))
            .Where(folder => IsWingetPackage(folder, packages))
            .Prepend(Path.Combine(localAppData, "Microsoft", "WindowsApps"))
            .Select(folder => Path.Combine(folder, "winget.exe"))
            .FirstOrDefault(File.Exists);
    }

    private static bool IsWingetPackage(string folder, string packages)
    {
        var name = Path.GetFileName(folder);
        return name.StartsWith(PackageName, StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(PackagePublisher, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetDirectoryName(folder), packages, StringComparison.OrdinalIgnoreCase);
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
