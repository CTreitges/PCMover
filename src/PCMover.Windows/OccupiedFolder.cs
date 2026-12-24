using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Windows;

/// <summary>
/// A folder with files that an import would write into although nobody agreed to that. Many programs do not tell Windows
/// their folder (PowerShell, Node.js), so <see cref="WindowsImporter.ForeignOwner"/> finds no owner for it. It may as well
/// be what an uninstalled program left behind, therefore the import asks instead of refusing the package.
/// </summary>
/// <param name="Owner">Another version of the program in the package that Windows lists there; null if it lists none.</param>
public sealed record OccupiedFolder(string Path, string? Owner)
{
    public string Description => Owner is null
        ? $"Der Ordner „{Path}“ enthält schon Dateien, und Windows nennt kein Programm dazu"
        : $"Der Ordner „{Path}“ enthält schon Dateien von „{Owner}“";

    /// <param name="replaced">The installed program the user agreed to replace; null if the program counts as not installed.</param>
    /// <param name="resolveRoot">Where the roots are; a test gives folders of its own.</param>
    internal static OccupiedFolder? Find(PackageManifest manifest, ProgramInfo? replaced, IReadOnlyList<ProgramInfo> installed, Func<KnownRoot, string> resolveRoot)
    {
        if (manifest.InstallRoot is not { } root || string.IsNullOrEmpty(manifest.InstallRelativePath) || manifest.Files.All(f => f.Kind != FileKind.Program))
        {
            return null;
        }
        var target = PathGuard.Resolve(resolveRoot(root), manifest.InstallRelativePath);
        if (replaced?.InstallLocation is { } own && !IsAroundARoot(own, resolveRoot) && PathGuard.RelativeIfBelow(own, target) is not null)
        {
            return null;
        }
        if (FirstWithFiles(resolveRoot(root), manifest.InstallRelativePath) is not { } relative)
        {
            return null;
        }
        // The program to replace may not name its folder. Then the folder has to carry its whole name, as Windows lists
        // the program and not as the package calls itself.
        if (replaced is not null && relative.Split('\\').Intersect(ProgramKeywords.From(replaced.Name).FullNames, StringComparer.OrdinalIgnoreCase).Any())
        {
            return null;
        }
        var folder = PathGuard.Resolve(resolveRoot(root), relative);
        var owner = installed.FirstOrDefault(p => p.InstallLocation is { } location && !IsAroundARoot(location, resolveRoot)
            && (PathGuard.RelativeIfBelow(location, folder) is not null || PathGuard.RelativeIfBelow(folder, location) is not null));
        return new OccupiedFolder(folder, owner?.Name);
    }

    /// <summary>
    /// Some entries name a whole root as their folder (Minecraft Launcher: C:\Program Files (x86)). Such an entry owns
    /// nothing, otherwise every program below would be its own.
    /// </summary>
    internal static bool IsAroundARoot(string location, Func<KnownRoot, string> resolveRoot) =>
        Enum.GetValues<KnownRoot>().Select(resolveRoot).Any(root => root.Length > 0 && PathGuard.RelativeIfBelow(location, root) is not null);

    /// <summary>
    /// The first folder on the way that is a program folder (PowerShell\7 for PowerShell\7\Modules\Foo), otherwise the
    /// install folder itself if anything lies in it. A vendor folder that only holds other folders is free for all.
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
                    : Directory.EnumerateFiles(folder).Any(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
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
