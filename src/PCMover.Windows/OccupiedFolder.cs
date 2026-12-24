using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Windows;

/// <summary>
/// A folder with files that an import would write into although nobody agreed to that. Many programs do not tell Windows
/// their folder (PowerShell, Node.js), so <see cref="WindowsImporter.ForeignOwner"/> finds no owner for it. It may as well
/// be what an uninstalled program left behind, therefore the import asks instead of refusing the package.
/// </summary>
/// <param name="Target">The folder the import writes into.</param>
/// <param name="Path">The folder that holds files: the target itself or one around it.</param>
/// <param name="Owner">The program Windows lists there, for example another version of the one in the package; null if it lists none.</param>
public sealed record OccupiedFolder(string Target, string Path, string? Owner)
{
    /// <summary>Always with the target: the folder around it may be the one of a vendor. The target comes from the package, so nothing in it may turn the line around.</summary>
    public string Description => ReportText.OneLine(
        (Path.Equals(Target, StringComparison.OrdinalIgnoreCase) ? $"Der Ordner „{Target}“ enthält schon Dateien" : $"Der Ordner „{Target}“ liegt in „{Path}“, und dort gibt es schon Dateien")
        + (Owner is null ? ", zu denen Windows kein Programm nennt" : $" von „{Owner}“"));

    /// <param name="replaced">The installed program the user agreed to replace; null if the program counts as not installed.</param>
    /// <param name="resolveRoot">Where the roots are; a test gives folders of its own.</param>
    internal static OccupiedFolder? Find(PackageManifest manifest, ProgramInfo? replaced, IReadOnlyList<ProgramInfo> installed, Func<KnownRoot, string> resolveRoot)
    {
        if (manifest.InstallRoot is not { } root || string.IsNullOrEmpty(manifest.InstallRelativePath) || manifest.Files.All(f => f.Kind != FileKind.Program))
        {
            return null;
        }
        var target = PathGuard.Resolve(resolveRoot(root), manifest.InstallRelativePath);
        var own = replaced?.InstallLocation is { } named && !IsAroundARoot(named, resolveRoot) ? named : null;
        // A listed folder always counts, whatever lies in it: ForeignOwner lets another version of the program pass, and the
        // user agreed to replace one version only (PostgreSQL 16, not 17).
        foreach (var program in installed)
        {
            if (!ReferenceEquals(program, replaced) && program.InstallLocation is { } location && !IsAroundARoot(location, resolveRoot)
                && !(own is not null && PathGuard.RelativeIfBelow(own, location) is "") && InOneAnother(location, target) && Directory.Exists(location))
            {
                return new OccupiedFolder(target, PathGuard.RelativeIfBelow(location, target) is not null ? location : target, program.Name);
            }
        }
        if (own is not null && PathGuard.RelativeIfBelow(own, target) is not null)
        {
            return null;
        }
        if (FirstWithFiles(resolveRoot(root), manifest.InstallRelativePath) is not { } relative)
        {
            return null;
        }
        // The program to replace may not name its folder, or only the one of its installer (PowerShell: Package Cache). Then
        // the folder has to carry its whole name, as Windows lists the program and not as the package calls itself.
        if (replaced is not null && (own is null || replaced.InstallFolderProblem is not null) && relative.Split('\\').Intersect(ProgramKeywords.From(replaced.Name).FullNames, StringComparer.OrdinalIgnoreCase).Any())
        {
            return null;
        }
        var folder = PathGuard.Resolve(resolveRoot(root), relative);
        // Its name would calm the user, so it is given only if its folder lies in the target, not somewhere beside it.
        return new OccupiedFolder(target, folder, own is not null && PathGuard.RelativeIfBelow(target, own) is not null ? replaced!.Name : null);
    }

    private static bool InOneAnother(string folder, string other) =>
        PathGuard.RelativeIfBelow(folder, other) is not null || PathGuard.RelativeIfBelow(other, folder) is not null;

    /// <summary>
    /// Some entries name a whole root as their folder (Minecraft Launcher: C:\Program Files (x86)). Such an entry owns
    /// nothing, otherwise every program below would be its own.
    /// </summary>
    internal static bool IsAroundARoot(string location, Func<KnownRoot, string> resolveRoot) =>
        Enum.GetValues<KnownRoot>().Select(resolveRoot).Any(root => root.Length > 0 && PathGuard.RelativeIfBelow(location, root) is not null);

    /// <summary>
    /// The first folder on the way that holds files (PowerShell\7 for PowerShell\7\Modules\Foo), otherwise the install
    /// folder itself if anything lies in it. Not only programs count: JetBrains and Java keep theirs in bin. A vendor folder
    /// that only holds other folders is free for all.
    /// </summary>
    private static string? FirstWithFiles(string root, string relativeFolder)
    {
        var parts = WinPath.Normalize(relativeFolder).Split('\\');
        for (var count = 1; count <= parts.Length; count++)
        {
            var relative = string.Join('\\', parts[..count]);
            var folder = PathGuard.Resolve(root, relative);
            if (!Directory.Exists(folder))
            {
                return null;
            }
            try
            {
                var occupied = count == parts.Length
                    ? Directory.EnumerateFileSystemEntries(folder).Any()
                    : Directory.EnumerateFiles(folder).Any(f => !f.EndsWith(@"\desktop.ini", StringComparison.OrdinalIgnoreCase));
                if (occupied)
                {
                    return relative;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // What lies in it cannot be told, so the user decides.
                return relative;
            }
        }
        return null;
    }
}
