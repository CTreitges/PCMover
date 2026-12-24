using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Core.Packaging;

/// <summary>
/// Which parts of an import need administrator rights: machine folders, machine registry, services, tasks and the
/// system PATH. The importer refuses on a non-empty list; the GUI shows the list before the start. Files the import
/// leaves out (<see cref="PackageRules.BlockedPlace"/>) need nothing.
/// </summary>
public static class AdminNeeds
{
    private static readonly KnownRoot[] MachineRoots =
        [KnownRoot.ProgramFiles, KnownRoot.ProgramFilesX86, KnownRoot.SystemDrive, KnownRoot.CommonStartMenu, KnownRoot.CommonDesktop];

    /// <param name="registryKeys">Keys the import would write (from the checked registry files, or the manifest roots before the check).</param>
    public static IReadOnlyList<string> Parts(PackageManifest manifest, ConflictChoice choice, Func<KnownRoot, string> resolveRoot, IEnumerable<string> registryKeys)
    {
        var parts = new List<string>();
        if (choice is ConflictChoice.SettingsOnly or ConflictChoice.Skip)
        {
            return parts;
        }
        if ((manifest.InstallRoot is { } root && MachineRoots.Contains(root)) || manifest.Files.Any(f => MachineRoots.Contains(f.Root) && PackageRules.BlockedPlace(manifest, f, resolveRoot) is null))
        {
            parts.Add("Programme-Ordner und gemeinsame Verknüpfungen");
        }
        // Same canonical form as the import check (RegistryGuard.Normalize), so both read the hive the same way.
        if (registryKeys.Any(k => !RegistryGuard.Normalize(k).StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase)))
        {
            parts.Add("Registry für alle Benutzer (HKLM)");
        }
        if (manifest.Services.Count > 0)
        {
            parts.Add("Dienste");
        }
        if (manifest.ScheduledTasks.Count > 0)
        {
            parts.Add("geplante Aufgaben");
        }
        if (manifest.PathEntries.Any(p => p.Scope == "Machine"))
        {
            parts.Add("System-PATH");
        }
        return parts;
    }
}
