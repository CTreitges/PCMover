using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Windows;

/// <summary>Maps <see cref="KnownRoot"/> to the folders of the current PC and back.</summary>
public static class WindowsRoots
{
    public static string Resolve(KnownRoot root) => root switch
    {
        KnownRoot.ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        KnownRoot.ProgramFilesX86 => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        KnownRoot.RoamingAppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        KnownRoot.LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        KnownRoot.LocalLowAppData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow"),
        KnownRoot.StartMenu => Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
        KnownRoot.CommonStartMenu => Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
        KnownRoot.Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        KnownRoot.CommonDesktop => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
        KnownRoot.Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        KnownRoot.SystemDrive => Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\",
        _ => throw new ArgumentOutOfRangeException(nameof(root), root, null),
    };

    /// <summary>Roots a program install folder may lie in, most specific first.</summary>
    private static readonly KnownRoot[] InstallRoots =
    [
        KnownRoot.ProgramFilesX86,
        KnownRoot.ProgramFiles,
        KnownRoot.LocalAppData,
        KnownRoot.RoamingAppData,
    ];

    /// <summary>Splits an absolute path into root and relative path; falls back to the system drive.</summary>
    public static (KnownRoot Root, string Relative, bool KnownRoot) Split(string absolutePath)
    {
        foreach (var root in InstallRoots)
        {
            var folder = Resolve(root);
            if (string.IsNullOrEmpty(folder))
            {
                continue;
            }
            var relative = PathGuard.RelativeIfBelow(folder, absolutePath);
            if (relative is { Length: > 0 })
            {
                return (root, relative, true);
            }
        }
        var drive = Resolve(KnownRoot.SystemDrive);
        var onDrive = PathGuard.RelativeIfBelow(drive, absolutePath);
        if (onDrive is not null)
        {
            return (KnownRoot.SystemDrive, onDrive, false);
        }
        throw new InvalidOperationException($"Pfad liegt nicht auf dem Systemlaufwerk: {absolutePath}");
    }
}
