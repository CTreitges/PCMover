namespace PCMover.Core.Model;

/// <summary>Folder roots a package file can be restored to. The Windows layer maps each root to a real folder.</summary>
public enum KnownRoot
{
    ProgramFiles,
    ProgramFilesX86,
    RoamingAppData,
    LocalAppData,
    LocalLowAppData,
    StartMenu,
    CommonStartMenu,
    Desktop,
    CommonDesktop,
    Documents,
    SystemDrive,
}

public enum Portability
{
    Green,
    Yellow,
    Red,
}

/// <summary>Content of manifest.json, package format version 3.</summary>
public sealed class PackageManifest
{
    public const int CurrentFormatVersion = 3;

    public int FormatVersion { get; set; } = CurrentFormatVersion;

    /// <summary>False while the export runs or after it was canceled; such packages are never imported.</summary>
    public bool Complete { get; set; }

    public string ProgramName { get; set; } = "";
    public string? DisplayVersion { get; set; }
    public string? Publisher { get; set; }
    public string? WingetId { get; set; }

    /// <summary>Install folder on the source PC, e.g. C:\Program Files\Foo.</summary>
    public string? InstallLocation { get; set; }

    /// <summary>Install folder as root + relative path, so it can be mapped on the target PC.</summary>
    public KnownRoot? InstallRoot { get; set; }
    public string? InstallRelativePath { get; set; }

    public DateTimeOffset ExportDate { get; set; }
    public string? SourceMachine { get; set; }
    public string? ExporterVersion { get; set; }

    public Portability Rating { get; set; }
    public List<string> RatingReasons { get; set; } = [];

    public List<PackageFile> Files { get; set; } = [];

    /// <summary>Package-relative paths of registry dump files (JSON, see <see cref="RegistryDump"/>).</summary>
    public List<string> RegistryFiles { get; set; } = [];

    /// <summary>
    /// Registry keys the export took (e.g. HKCU\Software\VideoLAN). The import writes only keys at or below these
    /// roots, and only roots that belong to one program (threat T3).
    /// </summary>
    public List<string> RegistryRoots { get; set; } = [];

    /// <summary>SHA-256 of the registry and task files, so they cannot be changed unnoticed either.</summary>
    public Dictionary<string, string> MetaFileHashes { get; set; } = [];

    /// <summary>PATH entries below the install folder, stored relative to it.</summary>
    public List<PathEntry> PathEntries { get; set; } = [];

    public List<ServiceEntry> Services { get; set; } = [];
    public List<TaskEntry> ScheduledTasks { get; set; } = [];
}

/// <summary>One file in the package: where it lies in the package and where it belongs on the target PC.</summary>
public sealed class PackageFile
{
    public string PackagePath { get; set; } = "";
    public KnownRoot Root { get; set; }
    public string TargetPath { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";

    /// <summary>Category for the conflict policy: program files are skipped with "settings only".</summary>
    public FileKind Kind { get; set; }
}

public enum FileKind
{
    Program,
    Settings,
    Shortcut,
    Document,
}

public sealed class PathEntry
{
    /// <summary>Scope of the PATH variable: Machine or User.</summary>
    public string Scope { get; set; } = "Machine";

    /// <summary>Path relative to the install folder ("" = the install folder itself).</summary>
    public string RelativeToInstall { get; set; } = "";
}

public sealed class ServiceEntry
{
    public string Name { get; set; } = "";
    public string? DisplayName { get; set; }

    /// <summary>Executable path relative to the install folder; arguments separately.</summary>
    public string ExecutableRelativeToInstall { get; set; } = "";
    public string? Arguments { get; set; }

    /// <summary>Account the service ran as, as in the registry (ObjectName); null in packages of older versions.</summary>
    public string? Account { get; set; }

    /// <summary>auto, demand or disabled.</summary>
    public string StartMode { get; set; } = "demand";

    /// <summary>Win32 service type as in the registry (16 = own process, 32 = shared, 1/2 = kernel/file system driver).</summary>
    public int ServiceType { get; set; } = 16;
}

public sealed class TaskEntry
{
    public string Name { get; set; } = "";

    /// <summary>Task folder, e.g. \ or \Vendor\.</summary>
    public string TaskPath { get; set; } = "\\";

    /// <summary>Package-relative path of the exported task XML.</summary>
    public string XmlFile { get; set; } = "";

    /// <summary>Executable the task runs, relative to the install folder, or null if outside of it.</summary>
    public string? ExecutableRelativeToInstall { get; set; }
    public string? ExternalExecutable { get; set; }
}
