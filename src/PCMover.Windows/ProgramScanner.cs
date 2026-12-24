using System.Text.RegularExpressions;
using Microsoft.Win32;
using PCMover.Core.Model;
using PCMover.Core.Rating;
using PCMover.Core.Safety;

namespace PCMover.Windows;

/// <summary>Finds installed programs in the uninstall registry keys (64-bit, 32-bit, current user).</summary>
public static partial class ProgramScanner
{
    private const string UninstallPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public static async Task<List<ProgramInfo>> ScanAsync(CancellationToken cancellationToken)
    {
        var winget = await WingetClient.ListInstalledAsync(cancellationToken).ConfigureAwait(false);
        var services = ServiceScanner.ReadAll();
        return Scan(winget, services);
    }

    public static List<ProgramInfo> Scan(IReadOnlyList<WingetEntry> winget, IReadOnlyList<ServiceInfo> services)
    {
        var programs = new Dictionary<string, ProgramInfo>(StringComparer.OrdinalIgnoreCase);
        (RegistryKey Root, string Label)[] sources =
        [
            (RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64), "HKLM"),
            (RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32), @"HKLM\Software\WOW6432Node"),
            (Registry.CurrentUser, "HKCU"),
        ];
        foreach (var (root, label) in sources)
        {
            using var uninstall = root.OpenSubKey(UninstallPath);
            if (uninstall is null)
            {
                continue;
            }
            foreach (var subName in uninstall.GetSubKeyNames())
            {
                using var key = uninstall.OpenSubKey(subName);
                var program = key is null ? null : Read(key);
                if (program is null || programs.ContainsKey(program.Name))
                {
                    continue;
                }
                program.UninstallKey = label == @"HKLM\Software\WOW6432Node"
                    ? $@"{label}\Microsoft\Windows\CurrentVersion\Uninstall\{subName}"
                    : $@"{label}\{UninstallPath}\{subName}";
                try
                {
                    Complete(program, winget, services);
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // One odd entry must not stop the whole list.
                    program.Rating = Portability.Red;
                    program.RatingReasons = [$"konnte nicht geprüft werden: {ex.Message}"];
                }
                programs[program.Name] = program;
            }
        }
        return [.. programs.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private static ProgramInfo? Read(RegistryKey key)
    {
        if (key.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(ReportText.WithoutHidden(name)))
        {
            return null;
        }
        // Updates and hotfixes belong to another entry.
        if (key.GetValue("ParentKeyName") is string || key.GetValue("ReleaseType") is string releaseType
            && (releaseType.Contains("Update", StringComparison.OrdinalIgnoreCase) || releaseType.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }
        var location = (key.GetValue("InstallLocation") as string)?.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(location))
        {
            location = GuessLocation(key.GetValue("DisplayIcon") as string) ?? GuessLocation(key.GetValue("UninstallString") as string);
        }
        return new ProgramInfo
        {
            // Without marks for the reading direction and the like: the import refuses them in the name of a program.
            Name = ReportText.WithoutHidden(name).Trim(),
            DisplayVersion = key.GetValue("DisplayVersion") as string,
            Publisher = key.GetValue("Publisher") as string,
            InstallLocation = string.IsNullOrWhiteSpace(location) ? null : Path.TrimEndingDirectorySeparator(location),
            EstimatedBytes = key.GetValue("EstimatedSize") is int kb ? kb * 1024L : 0,
            IsSystemComponent = key.GetValue("SystemComponent") is int sc && sc == 1,
        };
    }

    // DisplayIcon looks like "C:\Program Files\Foo\foo.exe",0.
    private static string? GuessLocation(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }
        var (exe, _) = ServiceScanner.SplitCommand(command.Split(',')[0]);
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !exe.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var folder = Path.GetDirectoryName(exe);
        if (folder is null || !Directory.Exists(folder))
        {
            return null;
        }
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programFiles = new[] { KnownRoot.ProgramFiles, KnownRoot.ProgramFilesX86 }.Select(WindowsRoots.Resolve);
        if (PathGuard.RelativeIfBelow(windows, folder) is not null
            || programFiles.Any(p => string.Equals(Path.TrimEndingDirectorySeparator(p), folder, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }
        return folder;
    }

    private static void Complete(ProgramInfo program, IReadOnlyList<WingetEntry> winget, IReadOnlyList<ServiceInfo> services)
    {
        program.WingetId = WingetListParser.FindId(winget, program.Name);
        program.InstallLocation ??= GuessByName(program.Name);
        if (program.InstallLocation is not null)
        {
            program.InstallLocationExists = Directory.Exists(program.InstallLocation);
            if (program.InstallLocationExists)
            {
                program.InstallLocationKnownRoot = WindowsRoots.Split(program.InstallLocation).KnownRoot;
                program.InstallFolderProblem = WindowsRoots.InstallFolderProblem(program.InstallLocation);
                var own = services.Where(s => PathGuard.RelativeIfBelow(program.InstallLocation, s.Executable) is not null).ToList();
                program.ServiceCount = own.Count;
                program.DriverServiceCount = own.Count(s => ServiceScanner.IsDriver(s.Type));
            }
        }
        (program.Rating, program.RatingReasons) = PortabilityRater.Rate(program);
    }

    /// <summary>
    /// MSI packages often leave InstallLocation and DisplayIcon empty (Notepad++, PuTTY). Then a folder in Program Files
    /// named exactly like the whole program name ("Notepad++", "PuTTY") is taken; the first word alone is not enough.
    /// </summary>
    internal static string? GuessByName(string displayName)
    {
        var keywords = ProgramKeywords.From(displayName);
        foreach (var root in RootsFor(displayName))
        {
            foreach (var name in keywords.FullNames)
            {
                var candidate = Path.Combine(WindowsRoots.Resolve(root), name);
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        return null;
    }

    /// <summary>A name with "x86" does not take the folder of the 64-bit edition beside it ("PowerShell 7-x86").</summary>
    internal static KnownRoot[] RootsFor(string displayName) =>
        X86().IsMatch(displayName) ? [KnownRoot.ProgramFilesX86] : [KnownRoot.ProgramFiles, KnownRoot.ProgramFilesX86];

    [GeneratedRegex(@"\b(x86|32-bit)\b", RegexOptions.IgnoreCase)]
    private static partial Regex X86();

    /// <summary>Finds a program by name or winget ID, e.g. to see whether an import target is installed already.</summary>
    public static ProgramInfo? Find(IEnumerable<ProgramInfo> programs, string name, string? wingetId) =>
        programs.FirstOrDefault(p => wingetId is not null && string.Equals(p.WingetId, wingetId, StringComparison.OrdinalIgnoreCase))
        ?? programs.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
