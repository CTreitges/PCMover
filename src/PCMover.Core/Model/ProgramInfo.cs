namespace PCMover.Core.Model;

/// <summary>An installed program as found on the source PC, before export.</summary>
public sealed class ProgramInfo
{
    public string Name { get; set; } = "";
    public string? DisplayVersion { get; set; }
    public string? Publisher { get; set; }
    public string? InstallLocation { get; set; }
    public string? WingetId { get; set; }

    /// <summary>Uninstall registry key the program was found under.</summary>
    public string? UninstallKey { get; set; }

    /// <summary>Size estimate in bytes (EstimatedSize from the uninstall key or measured).</summary>
    public long EstimatedBytes { get; set; }

    public bool IsSystemComponent { get; set; }
    public bool InstallLocationExists { get; set; }
    public bool InstallLocationKnownRoot { get; set; }

    /// <summary>Why the import would refuse the install folder (PackageRules.CheckInstallFolder); null if it takes it.</summary>
    public string? InstallFolderProblem { get; set; }

    public int ServiceCount { get; set; }
    public int DriverServiceCount { get; set; }

    public Portability Rating { get; set; }
    public List<string> RatingReasons { get; set; } = [];
}
