using PCMover.Core.Model;

namespace PCMover.Core.Presentation;

/// <summary>Which programs the export list shows and in which order.</summary>
public static class ProgramFilter
{
    /// <summary>
    /// Hides red programs without an install folder by default (runtimes, SDKs, drivers without files: on a fresh
    /// runner 438 of 505 entries). "Alle anzeigen" shows them, still red and not selectable.
    /// Order: green, yellow, red, then by name.
    /// </summary>
    public static List<ProgramInfo> Visible(IEnumerable<ProgramInfo> programs, bool showAll) =>
        [.. programs
            .Where(p => showAll || p.Rating != Portability.Red || p.InstallLocationExists)
            .OrderBy(p => p.Rating)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];

    public static bool CanExport(ProgramInfo program) => program.Rating != Portability.Red;
}
