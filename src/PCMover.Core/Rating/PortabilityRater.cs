using PCMover.Core.Model;

namespace PCMover.Core.Rating;

/// <summary>
/// Traffic light per program: green = portable, yellow = portable with a note, red = not portable (not exported).
/// </summary>
public static class PortabilityRater
{
    public const long LargeProgramBytes = 4L * 1024 * 1024 * 1024;

    public static (Portability Rating, List<string> Reasons) Rate(ProgramInfo program)
    {
        var red = new List<string>();
        var yellow = new List<string>();

        if (program.DriverServiceCount > 0)
        {
            red.Add($"{program.DriverServiceCount} Treiber-Dienst(e): Treiber lassen sich nicht kopieren, bitte auf dem Ziel-PC neu installieren");
        }
        if (program.IsSystemComponent)
        {
            red.Add("Windows-Komponente oder Systemteil");
        }
        if (IsStoreApp(program.InstallLocation))
        {
            red.Add("Microsoft-Store-App: bitte auf dem Ziel-PC aus dem Store installieren");
        }
        var hasWinget = !string.IsNullOrWhiteSpace(program.WingetId);
        if (!hasWinget && !program.InstallLocationExists)
        {
            red.Add("kein Installationsordner gefunden und keine winget-ID: nichts zum Übertragen");
        }

        if (program.InstallLocationShared)
        {
            const string shared = "Installationsordner liegt in einem AppData-Ordner, den sich viele Programme teilen, und wird nicht kopiert";
            if (hasWinget)
            {
                yellow.Add($"{shared}: winget installiert das Programm auf dem Ziel-PC neu");
            }
            else
            {
                red.Add($"{shared}: ohne winget-ID bitte auf dem Ziel-PC neu installieren");
            }
        }

        if (!hasWinget && program.InstallLocationExists)
        {
            yellow.Add("keine winget-ID: Programmordner wird kopiert; fehlende Laufzeitbibliotheken sind möglich");
        }
        if (program.InstallLocationExists && !program.InstallLocationKnownRoot)
        {
            yellow.Add("Installationsordner liegt nicht unter Programme oder AppData: wird an denselben Pfad kopiert");
        }
        if (program.ServiceCount > program.DriverServiceCount)
        {
            yellow.Add("Windows-Dienst: Import braucht Administratorrechte");
        }
        if (program.EstimatedBytes > LargeProgramBytes)
        {
            yellow.Add($"groß ({program.EstimatedBytes / 1024 / 1024 / 1024} GB): Export dauert länger");
        }

        if (red.Count > 0)
        {
            return (Portability.Red, red);
        }
        return yellow.Count > 0 ? (Portability.Yellow, yellow) : (Portability.Green, []);
    }

    private static bool IsStoreApp(string? installLocation) =>
        installLocation is not null
        && installLocation.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
}
