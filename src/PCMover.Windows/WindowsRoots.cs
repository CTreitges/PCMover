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

    /// <summary>
    /// Splits an absolute path into root and relative path; falls back to the system drive. A path under a second folder
    /// name (German Windows: C:\Programme\Foo, AppData\Local\Anwendungsdaten\Foo) counts as the folder it leads to,
    /// because the import refuses the second name.
    /// </summary>
    public static (KnownRoot Root, string Relative, bool KnownRoot) Split(string absolutePath) => Split(absolutePath, Resolve);

    /// <param name="resolveRoot">Where the roots are; a test gives folders of its own.</param>
    internal static (KnownRoot Root, string Relative, bool KnownRoot) Split(string absolutePath, Func<KnownRoot, string> resolveRoot)
    {
        var named = BelowInstallRoot(absolutePath, resolveRoot);
        if (named is null || PackageRules.IsBehindSecondNameOfAppData(named.Value.Root, named.Value.Relative, resolveRoot))
        {
            named = BehindFolderLinks(absolutePath, resolveRoot) ?? named;
        }
        if (named is { } found)
        {
            return (found.Root, found.Relative, true);
        }
        var drive = resolveRoot(KnownRoot.SystemDrive);
        var onDrive = PathGuard.RelativeIfBelow(drive, absolutePath);
        if (onDrive is not null)
        {
            return (KnownRoot.SystemDrive, onDrive, false);
        }
        throw new InvalidOperationException($"Pfad liegt nicht auf dem Systemlaufwerk: {absolutePath}");
    }

    /// <summary>
    /// Why the import would refuse a package with this install folder; null if it takes it. A junction the user set up on
    /// this PC (C:\Tools leads to D:\Tools) does not count, because the other PC has a plain folder there.
    /// </summary>
    public static string? InstallFolderProblem(string absolutePath) => InstallFolderProblem(absolutePath, Resolve);

    /// <param name="resolveRoot">Where the roots are; a test gives folders of its own.</param>
    internal static string? InstallFolderProblem(string absolutePath, Func<KnownRoot, string> resolveRoot)
    {
        var (root, relative, _) = Split(absolutePath, resolveRoot);
        var manifest = new PackageManifest { InstallRoot = root, InstallRelativePath = relative };
        if (PackageRules.CheckInstallFolder(manifest, resolveRoot) is not { } problem)
        {
            return null;
        }
        return root == KnownRoot.SystemDrive && PackageRules.CheckInstallPlace(manifest, resolveRoot) is null && LeadsToAnAllowedPlace(absolutePath, resolveRoot)
            ? null
            : problem;
    }

    /// <summary>
    /// Whether the junctions on the way lead to another drive or to a folder the import takes. The ones Windows sets up
    /// itself do not (C:\Dokumente und Einstellungen is C:\Users), and those the other PC has as well.
    /// </summary>
    private static bool LeadsToAnAllowedPlace(string absolutePath, Func<KnownRoot, string> resolveRoot)
    {
        try
        {
            var real = PathGuard.RealFolder(absolutePath);
            if (PathGuard.RelativeIfBelow(PathGuard.RealFolder(resolveRoot(KnownRoot.SystemDrive)), real) is null)
            {
                return true;
            }
            var (root, relative, _) = Split(real, resolveRoot);
            return PackageRules.CheckInstallPlace(new PackageManifest { InstallRoot = root, InstallRelativePath = relative }, resolveRoot) is null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static (KnownRoot Root, string Relative)? BelowInstallRoot(string absolutePath, Func<KnownRoot, string> resolveRoot)
    {
        foreach (var root in InstallRoots)
        {
            var folder = resolveRoot(root);
            if (string.IsNullOrEmpty(folder))
            {
                continue;
            }
            var relative = PathGuard.RelativeIfBelow(folder, absolutePath);
            if (relative is { Length: > 0 })
            {
                return (root, relative);
            }
        }
        return null;
    }

    /// <summary>
    /// The install root a path leads to if folders on the way are junctions, however many; otherwise null. Follows one
    /// junction after the other and stops at the first name the import takes, because the next one may be a junction of
    /// the user (C:\Programme\Foo is C:\Program Files\Foo, wherever the user moved that). The roots count with their
    /// real place as well: the profile may lie on another drive.
    /// </summary>
    private static (KnownRoot Root, string Relative)? BehindFolderLinks(string absolutePath, Func<KnownRoot, string> resolveRoot)
    {
        try
        {
            var realRoots = InstallRoots.ToDictionary(root => root, root => resolveRoot(root) is { Length: > 0 } folder ? PathGuard.RealFolder(folder) : "");
            string? path = absolutePath;
            for (var links = 0; path is not null && links <= PathGuard.MaxLinks; links++)
            {
                if ((BelowInstallRoot(path, resolveRoot) ?? BelowInstallRoot(path, root => realRoots[root])) is { } found
                    && !PackageRules.IsBehindSecondNameOfAppData(found.Root, found.Relative, resolveRoot))
                {
                    return found;
                }
                path = PathGuard.FollowFirstLink(path);
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not readable without admin rights: keep the name as registered, one program must not stop the scan.
            return null;
        }
    }
}
