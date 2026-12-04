namespace PCMover.Core.Safety;

/// <summary>
/// Services and scheduled tasks may only run programs from the imported install folder (threat T4);
/// anything else needs an explicit OK by the user.
/// </summary>
public static class CommandGuard
{
    public static bool IsInsideInstall(string? executableRelativeToInstall) =>
        !string.IsNullOrWhiteSpace(executableRelativeToInstall)
        && PathGuard.IsSafeRelative(executableRelativeToInstall, out _);

    /// <summary>Command line for winget; only exact IDs from the winget source (threat T8).</summary>
    public static IReadOnlyList<string> WingetInstallArguments(string wingetId)
    {
        if (!IsValidWingetId(wingetId))
        {
            throw new UnsafePackageException($"Ungültige winget-ID „{wingetId}“");
        }
        return
        [
            "install", "--id", wingetId, "--exact", "--source", "winget", "--silent",
            "--accept-source-agreements", "--accept-package-agreements", "--disable-interactivity",
        ];
    }

    /// <summary>winget IDs look like Publisher.Package with letters, digits, dot, dash, underscore and plus.</summary>
    public static bool IsValidWingetId(string? id) =>
        !string.IsNullOrWhiteSpace(id)
        && id.Length <= 128
        && id.Contains('.')
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+');
}
