using System.Collections.Concurrent;
using System.Xml.Linq;
using PCMover.Core.Model;

namespace PCMover.Core.Safety;

/// <summary>
/// Rules that tie what an import may write or run to what the package really contains (threats T2, T4):
/// the install folder must be a program folder, program files and system-drive files must lie inside it, and
/// services and tasks may only run executables that are program files of the package.
/// Rules with a resolveRoot also look at the folders of this PC, because a folder can have a second name there.
/// </summary>
public static class PackageRules
{
    /// <summary>Top folders of the system drive a program must never be installed into.</summary>
    private static readonly HashSet<string> ProtectedSystemDriveFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users", "Documents and Settings", "Boot",
        "Recovery", "System Volume Information", "$Recycle.Bin", "PerfLogs", "$WinREAgent", "EFI",
    };

    /// <summary>Roots where files may only lie inside the program's install folder.</summary>
    private static readonly HashSet<KnownRoot> InstallOnlyRoots = [KnownRoot.SystemDrive];

    /// <summary>Roots the export takes settings from; "settings only" writes nowhere else.</summary>
    private static readonly HashSet<KnownRoot> SettingsRoots = [KnownRoot.RoamingAppData, KnownRoot.LocalAppData, KnownRoot.LocalLowAppData];

    /// <summary>Roots the export takes links (.lnk) from; they take nothing else.</summary>
    private static readonly HashSet<KnownRoot> LinkRoots = [KnownRoot.StartMenu, KnownRoot.CommonStartMenu, KnownRoot.Desktop, KnownRoot.CommonDesktop];

    /// <summary>
    /// Roots below which nothing is written through a junction. On the system drive it leads around the protected
    /// folders (German Windows: C:\Programme is C:\Program Files, C:\Dokumente und Einstellungen is C:\Users), in
    /// Documents to other folders of the user (Documents\Eigene Bilder is Pictures). The other roots stay open: users move AppData and program folders to another drive and leave a junction behind. Only
    /// a top folder of AppData that leads back into AppData is refused there (<see cref="SecondNameOfAppData"/>).
    /// </summary>
    private static readonly HashSet<KnownRoot> RootsWithoutFolderLinks = [KnownRoot.SystemDrive, KnownRoot.Documents, .. LinkRoots];

    /// <summary>The user's Start Menu as seen from RoamingAppData: a second way to the folder of the root StartMenu.</summary>
    private const string StartMenuBelowRoamingAppData = @"Microsoft\Windows\Start Menu";

    /// <summary>
    /// Why the import refuses the install folder and with it the whole package; null if it takes it. The export asks as
    /// well (WindowsRoots.InstallFolderProblem) and packs no folder that would be refused.
    /// </summary>
    public static string? CheckInstallFolder(PackageManifest manifest, Func<KnownRoot, string> resolveRoot) =>
        CheckInstallPlace(manifest, resolveRoot)
        ?? (manifest.InstallRoot is { } root && WinPath.Normalize(manifest.InstallRelativePath ?? "") is var relative && ThroughFolderLink(root, relative, resolveRoot) is { } link
            ? $"Installationsordner „{relative}“ {link}"
            : null);

    /// <summary>The same without a look at the junctions of this PC.</summary>
    public static string? CheckInstallPlace(PackageManifest manifest, Func<KnownRoot, string> resolveRoot)
    {
        if (manifest.InstallRoot is not { } root)
        {
            return manifest.InstallRelativePath is null ? null : "Installationsordner ohne Wurzel";
        }
        var relative = WinPath.Normalize(manifest.InstallRelativePath ?? "");
        if (relative.Length == 0)
        {
            return $"Installationsordner ist die Wurzel {manifest.InstallRoot} selbst";
        }
        if (!PathGuard.IsSafeRelative(relative, out var reason))
        {
            return $"Installationsordner „{relative}“: {reason}";
        }
        if (manifest.InstallRoot is not (KnownRoot.ProgramFiles or KnownRoot.ProgramFilesX86 or KnownRoot.LocalAppData
            or KnownRoot.RoamingAppData or KnownRoot.SystemDrive))
        {
            return $"Installationsordner in {manifest.InstallRoot} ist nicht erlaubt";
        }
        if (manifest.InstallRoot == KnownRoot.SystemDrive && ProtectedSystemDriveFolders.Contains(relative.Split('\\')[0]))
        {
            return $"Installationsordner „{relative}“ liegt in einem geschützten Systemordner";
        }
        if (manifest.InstallRoot == KnownRoot.SystemDrive && OverlapsAnotherRoot(PathGuard.Resolve(resolveRoot(KnownRoot.SystemDrive), relative), resolveRoot))
        {
            return $"Installationsordner „{relative}“ liegt in einem Ordner mit eigenen Regeln (Dokumente, Desktop, AppData) oder umschließt ihn";
        }
        if (root is KnownRoot.ProgramFiles or KnownRoot.ProgramFilesX86 && IsWindowsPowerShellFolder(relative.Split('\\')[0]))
        {
            return $"Installationsordner „{relative}“ gehört zu Windows PowerShell";
        }
        // Neither inside the Start Menu nor around it: program files count as "inside the install folder".
        if (manifest.InstallRoot == KnownRoot.RoamingAppData
            && (WinPath.RelativeIfBelow(StartMenuBelowRoamingAppData, relative) is not null || WinPath.RelativeIfBelow(relative, StartMenuBelowRoamingAppData) is not null))
        {
            return $"Installationsordner „{relative}“ liegt im Startmenü oder umschließt es";
        }
        if (IsSharedInstallFolder(root, relative))
        {
            return $"Installationsordner „{relative}“ liegt in einem AppData-Ordner, den sich viele Programme teilen";
        }
        return null;
    }

    /// <summary>
    /// Users move Documents, the desktop or AppData to folders like C:\Daten. As an install folder on the system drive such
    /// a place would escape the rules that hold below its own root.
    /// </summary>
    private static bool OverlapsAnotherRoot(string folder, Func<KnownRoot, string> resolveRoot) =>
        Enum.GetValues<KnownRoot>().Where(root => root != KnownRoot.SystemDrive).Select(resolveRoot).Where(other => other.Length > 0)
            .Any(other => InOneAnother(other, folder) || LiesInOneWith(other, folder));

    private static bool LiesInOneWith(string root, string folder)
    {
        try
        {
            return InOneAnother(PathGuard.RealFolder(root), folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Where the root really lies cannot be told, so it may be this folder.
            return true;
        }
    }

    /// <summary>
    /// A folder of AppData many programs share is no install folder: Windows and Office start files from some of them
    /// (WindowsApps, XLSTART). Two of them hold a folder for each program, which is fine: Programs (installs per user)
    /// and the portable programs of winget.
    /// </summary>
    private static bool IsSharedInstallFolder(KnownRoot root, string relativeFolder)
    {
        if (root is not (KnownRoot.LocalAppData or KnownRoot.RoamingAppData))
        {
            return false;
        }
        var folder = WinPath.Normalize(relativeFolder);
        return IsSharedAppDataFolder(folder.Split('\\')[0])
            && !(root == KnownRoot.LocalAppData && FoldersWithOneFolderPerProgram.Any(f => WinPath.RelativeIfBelow(f, folder) is { Length: > 0 }));
    }

    private static readonly string[] FoldersWithOneFolderPerProgram = ["Programs", @"Microsoft\WinGet\Packages"];

    private static string? ThroughFolderLink(KnownRoot root, string relativeFolder, Func<KnownRoot, string> resolveRoot)
    {
        var link = RootsWithoutFolderLinks.Contains(root) ? PathGuard.FindFolderLink(resolveRoot(root), relativeFolder)
            : SettingsRoots.Contains(root) ? SecondNameOfAppData(resolveRoot(root), relativeFolder, resolveRoot)
            : null;
        return link is null ? null : $"führt über die Ordner-Verknüpfung „{link}“ (Junction) an einen anderen Ort";
    }

    /// <summary>
    /// The top folder of the path if it is a link that leads back into AppData (German Windows:
    /// AppData\Local\Anwendungsdaten is AppData\Local), or null. Behind it the rules on the folder names see the wrong
    /// names. A link to any other place is a folder the user moved, which stays open. Only the top folder counts: that
    /// is where Windows has such names, and packages have many settings files.
    /// </summary>
    private static string? SecondNameOfAppData(string appData, string relativeFolder, Func<KnownRoot, string> resolveRoot)
    {
        if (PathGuard.FindFolderLink(appData, relativeFolder.Split('\\', '/')[0]) is not { } link)
        {
            return null;
        }
        try
        {
            // The name in the link and, if that is a link again, the end of the chain. A link that cannot be read stays
            // what it is, a folder of AppData.
            var targets = new[] { PathGuard.LinkTarget(link) ?? link, PathGuard.RealFolder(link) };
            // AppData as this PC names it, and where it really lies if the user moved it or the profile to another drive.
            // A redirected folder Windows cannot reach has no path.
            var appDataFolders = SettingsRoots.Select(resolveRoot).Where(folder => folder.Length > 0).SelectMany(folder => new[] { folder, RealAppDataFolders.GetOrAdd(folder, PathGuard.RealFolder) }).ToList();
            return targets.Any(target => appDataFolders.Any(folder => InOneAnother(folder, target))) ? link : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Where it leads cannot be told, so nothing is written through it.
            return link;
        }
    }

    /// <summary>Where the AppData folders of this PC really lie; looked up once, not again for every settings file.</summary>
    private static readonly ConcurrentDictionary<string, string> RealAppDataFolders = new();

    /// <summary>Whether the path starts with a second name of AppData, so that an import would refuse it.</summary>
    public static bool IsBehindSecondNameOfAppData(KnownRoot root, string relativeFolder, Func<KnownRoot, string> resolveRoot) =>
        SettingsRoots.Contains(root) && SecondNameOfAppData(resolveRoot(root), relativeFolder, resolveRoot) is not null;

    private static bool InOneAnother(string folder, string other) =>
        PathGuard.RelativeIfBelow(folder, other) is not null || PathGuard.RelativeIfBelow(other, folder) is not null;

    /// <summary>
    /// Why the import leaves a file out and names it in its report, like a locked registry key (threat T3); null if
    /// the place is fine. The rules keep files where the export finds their kind: nothing but a link reaches the Start
    /// Menu and its autostart folder (the counterpart to the lock on Run keys), "settings only", which writes settings
    /// files, writes into the AppData folders only, and no document or link overwrites a program. They hold above the folder names inside the
    /// Start Menu, so a localized second name of Programs or Startup changes nothing.
    /// </summary>
    public static string? BlockedPlace(PackageManifest manifest, PackageFile file, Func<KnownRoot, string> resolveRoot)
    {
        var wrongRoot = file.Kind switch
        {
            // Inside the install folder, see CheckFilePlace.
            FileKind.Program => null,
            FileKind.Settings => SettingsRoots.Contains(file.Root) ? null : "Einstellungsdatei außerhalb der AppData-Ordner",
            FileKind.Document => file.Root == KnownRoot.Documents ? null : "Dokument außerhalb des Dokumente-Ordners",
            FileKind.Shortcut => LinkRoots.Contains(file.Root) ? null : "Verknüpfung außerhalb von Startmenü und Desktop",
            // The manifest can hold any number here.
            _ => "unbekannte Dateiart",
        };
        if (wrongRoot is not null)
        {
            return wrongRoot;
        }
        if (file.Kind == FileKind.Settings && !InProgramSettingsFolder(manifest, file.TargetPath))
        {
            return "Einstellungsdatei außerhalb der Ordner dieses Programms";
        }
        if (file.Kind == FileKind.Document && !InProgramDocumentsFolder(manifest, file.TargetPath))
        {
            return "Dokument außerhalb des Ordners dieses Programms";
        }
        if (file.Root == KnownRoot.RoamingAppData && WinPath.RelativeIfBelow(StartMenuBelowRoamingAppData, file.TargetPath) is not null)
        {
            return "Startmenü und Autostart nur über die Wurzel StartMenu";
        }
        if (LinkRoots.Contains(file.Root) && !(file.Kind == FileKind.Shortcut && file.TargetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)))
        {
            return "in Startmenü, Autostart und Desktop nur Verknüpfungen (.lnk)";
        }
        var target = WinPath.Normalize(file.TargetPath);
        var folder = target[..Math.Max(0, target.LastIndexOf('\\'))];
        return ThroughFolderLink(file.Root, folder, resolveRoot);
    }

    /// <summary>
    /// A settings file must lie in a folder of the program, as the export finds them (WindowsExporter.MatchingFolders):
    /// a top folder named like the program, or vendor\program. Otherwise "settings only" could overwrite another
    /// program that lives in AppData (winget.exe in WindowsApps, OneDrive, XLSTART). Folders many programs share
    /// count as neither, on both levels and whatever the package calls itself: Programs holds per-user installs, which
    /// settings never overwrite.
    /// </summary>
    private static bool InProgramSettingsFolder(PackageManifest manifest, string targetPath)
    {
        var parts = WinPath.Normalize(targetPath).Split('\\');
        if (parts.Length < 2 || IsSharedAppDataFolder(parts[0]))
        {
            return false;
        }
        var keywords = ProgramKeywords.From(manifest.ProgramName);
        return keywords.Matches(parts[0]) || parts.Length >= 3 && keywords.Matches(parts[1]) && !IsSharedAppDataFolder(parts[1]);
    }

    /// <summary>A document must lie in a top folder of Documents named like the program, as the export finds them.</summary>
    private static bool InProgramDocumentsFolder(PackageManifest manifest, string targetPath)
    {
        var parts = WinPath.Normalize(targetPath).Split('\\');
        return parts.Length >= 2 && !IsWindowsPowerShellFolder(parts[0]) && ProgramKeywords.From(manifest.ProgramName).Matches(parts[0]);
    }

    /// <summary>
    /// The folder in Documents whose profile Windows PowerShell runs at every start, and the one in Program Files whose
    /// modules it loads for all users. They belong to Windows and to no program, so the export takes nothing from them and
    /// the import writes nothing into them.
    /// </summary>
    public static bool IsWindowsPowerShellFolder(string name) => name.Equals("WindowsPowerShell", StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> SharedAppDataFolders = new(StringComparer.OrdinalIgnoreCase) { "Microsoft", "Programs", "Packages", "Temp" };

    /// <summary>A top folder of AppData many programs share. The export takes no settings from it, the import writes none into it.</summary>
    public static bool IsSharedAppDataFolder(string name) => SharedAppDataFolders.Contains(name);

    /// <summary>Program files and every file on the system drive must lie inside the install folder.</summary>
    public static string? CheckFilePlace(PackageManifest manifest, PackageFile file)
    {
        var mustBeInside = file.Kind == FileKind.Program || InstallOnlyRoots.Contains(file.Root);
        if (!mustBeInside)
        {
            return null;
        }
        if (manifest.InstallRoot != file.Root || manifest.InstallRelativePath is null
            || WinPath.RelativeIfBelow(manifest.InstallRelativePath, file.TargetPath) is not { Length: > 0 })
        {
            return $"Datei „{file.Root}\\{file.TargetPath}“ liegt außerhalb des Installationsordners";
        }
        return null;
    }

    /// <summary>
    /// Why an entry of the package does not go into the PATH; null if it may. Windows splits the PATH at ";" and fills in
    /// %VAR%: "a;\Tools" would be a second folder nobody has checked. The export leaves such an entry out.
    /// </summary>
    public static string? CheckPathEntry(PackageManifest manifest, PathEntry entry)
    {
        if (!PathGuard.IsSafeRelative(entry.RelativeToInstall, out var reason))
        {
            return reason;
        }
        return $"{manifest.InstallRelativePath}{entry.RelativeToInstall}".IndexOfAny([';', '%']) >= 0
            ? "Semikolon oder Prozentzeichen (Windows würde im PATH einen anderen Ordner lesen)"
            : null;
    }

    /// <summary>Program files of the package, relative to the install folder (e.g. bin\app.exe).</summary>
    public static HashSet<string> PackagedProgramFiles(PackageManifest manifest, Func<KnownRoot, string> resolveRoot)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (manifest.InstallRoot is null || manifest.InstallRelativePath is null)
        {
            return result;
        }
        // A file the import leaves out is neither checked nor written, so it is no program file of the package.
        foreach (var file in manifest.Files.Where(f => f.Kind == FileKind.Program && f.Root == manifest.InstallRoot && BlockedPlace(manifest, f, resolveRoot) is null))
        {
            var relative = WinPath.RelativeIfBelow(manifest.InstallRelativePath, file.TargetPath);
            if (relative is { Length: > 0 })
            {
                result.Add(relative);
            }
        }
        return result;
    }

    /// <summary>A service may only run a program file of the package (not cmd.exe or other system tools).</summary>
    public static bool ServiceRunsPackagedFile(ServiceEntry service, HashSet<string> packaged) =>
        PathGuard.IsSafeRelative(service.ExecutableRelativeToInstall, out _)
        && packaged.Contains(WinPath.Normalize(service.ExecutableRelativeToInstall));

    /// <summary>A task may only run program files of the package (see <see cref="PrepareTaskXml"/>).</summary>
    public static bool TaskRunsPackagedFiles(string taskXml, string? sourceInstallLocation, HashSet<string> packaged) =>
        PrepareTaskXml(taskXml, sourceInstallLocation, @"C:\PCMoverCheck", packaged) is not null;

    /// <summary>
    /// Returns the task XML exactly as it will be registered, or null if it runs anything but program files of the
    /// package. Commands are read from the parsed XML (entities and "/" decoded, as Windows reads them) and then
    /// written back as absolute paths into the imported install folder, so the checked text is the registered text
    /// (review round 2). COM handler actions are never allowed; <see cref="TaskRights"/> cleans account and rights.
    /// </summary>
    public static string? PrepareTaskXml(string taskXml, string? sourceInstallLocation, string targetInstallDirectory, HashSet<string> packaged, ICollection<string>? rights = null)
    {
        if (sourceInstallLocation is null || TaskRights.Parse(taskXml) is not { } doc)
        {
            return null;
        }
        var actions = doc.Descendants().Where(e => e.Name.LocalName == "Actions").Elements().ToList();
        if (actions.Count == 0 || actions.Any(a => a.Name.LocalName != "Exec"))
        {
            return null;
        }
        foreach (var exec in actions)
        {
            // Exactly one: a second command would be registered without a check (review round 3).
            if (exec.Elements().Where(e => e.Name.LocalName == "Command").ToList() is not [var commandElement])
            {
                return null;
            }
            var command = commandElement.Value.Trim().Trim('"');
            if (command.Length == 0 || command.Contains('%'))
            {
                return null;
            }
            var relative = WinPath.RelativeIfBelow(sourceInstallLocation, command);
            if (relative is null || !PathGuard.IsSafeRelative(relative, out _) || !packaged.TryGetValue(relative, out var packagedFile))
            {
                return null;
            }
            // Spelling of the packaged file, so the registered command names exactly the imported file.
            commandElement.Value = $"\"{WinPath.Normalize(targetInstallDirectory)}\\{packagedFile}\"";
        }
        TaskRights.Clean(doc, rights);
        return TaskRights.Text(doc);
    }

    /// <summary>Task folder and name: no \Microsoft\ folders (Windows' own tasks), no path tricks in the name.</summary>
    public static string? CheckTaskPlace(TaskEntry task)
    {
        var folder = task.TaskPath.Replace('/', '\\');
        // Separators at the end do not count, "\" alone is the top folder.
        var parts = folder.TrimEnd('\\').Split('\\')[1..];
        // An empty part or a short name (MICROS~1) would hide the Windows folder from the check below (review round 3).
        if (!folder.StartsWith('\\') || parts.Any(p => string.IsNullOrWhiteSpace(p.Replace(".", "")) || PathGuard.IsShortName(p))
            || folder.IndexOfAny(['"', '<', '>', '|', ':', '*', '?']) >= 0 || ReportText.HasHidden(folder))
        {
            return $"Aufgabenordner „{task.TaskPath}“ ist ungültig";
        }
        if (parts.Length > 0 && parts[0].TrimStart().StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase))
        {
            return $"Aufgabenordner „{task.TaskPath}“ gehört Windows";
        }
        if (task.Name.Length == 0 || task.Name.IndexOfAny(['\\', '/', '"', '<', '>', '|', ':', '*', '?']) >= 0 || task.Name.Trim() != task.Name || ReportText.HasHidden(task.Name))
        {
            return $"Aufgabenname „{ReportText.Printable(task.Name)}“ ist ungültig";
        }
        return null;
    }

    /// <summary>
    /// A registry root from the manifest counts only if it belongs to this program (review round 2): the last key part
    /// is one of the program's names, an uninstall entry carries the program's DisplayName, HKCR\Applications\x.exe
    /// names a program file of the package.
    /// </summary>
    public static bool RootBelongsToProgram(string root, PackageManifest manifest, IEnumerable<RegistryDump> dumps, HashSet<string> packaged)
    {
        var path = RegistryGuard.Normalize(root);
        if (!RegistryGuard.IsAllowedRoot(path, out _))
        {
            return false;
        }
        var parts = path.Split('\\');
        var last = parts[^1];
        if (parts[0].Equals("HKCR", StringComparison.OrdinalIgnoreCase))
        {
            return packaged.Any(p => Path.GetFileName(p.Replace('\\', '/')).Equals(last, StringComparison.OrdinalIgnoreCase));
        }
        if (path.Contains(@"\CurrentVersion\Uninstall\", StringComparison.OrdinalIgnoreCase))
        {
            return dumps.SelectMany(d => d.Keys)
                .Where(k => RegistryGuard.Normalize(k.Path).Equals(path, StringComparison.OrdinalIgnoreCase))
                .SelectMany(k => k.Values)
                .Any(v => v.Name.Equals("DisplayName", StringComparison.OrdinalIgnoreCase) && ReportText.WithoutHidden(v.Data).Trim().Equals(manifest.ProgramName.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        return ProgramKeywords.From(manifest.ProgramName).Matches(last);
    }

    /// <summary>
    /// Commands Windows runs from an uninstall entry. The import never replaces them in an entry the target PC already
    /// has: uninstalling that program would then run a command from the package (review round 3, N1).
    /// </summary>
    public static readonly IReadOnlySet<string> UninstallCommands =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "UninstallString", "QuietUninstallString", "ModifyPath", "BundleCachePath" };

    /// <summary>
    /// True if an uninstall entry of the target PC belongs to the program of the package. Compared without version and
    /// brackets ("Foo 1.2 (x64 de)" and "Foo 1.3"); a name without such a short form ("Microsoft 365") must be the same.
    /// An entry without a name counts as another program.
    /// </summary>
    public static bool IsSameProgram(string programName, string? targetName)
    {
        if (string.IsNullOrWhiteSpace(targetName))
        {
            return false;
        }
        var ours = ProgramKeywords.From(programName).FullNames;
        // As the scan reads names: the package never has a hidden character, the entry in the registry may.
        targetName = ReportText.WithoutHidden(targetName);
        var theirs = ProgramKeywords.From(targetName).FullNames;
        return ours.Count > 0 && theirs.Count > 0
            ? ours.Intersect(theirs, StringComparer.OrdinalIgnoreCase).Any()
            : programName.Trim().Equals(targetName.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Windows path operations on strings, so they behave the same in the Linux tests.</summary>
public static class WinPath
{
    public static string Normalize(string path) => path.Replace('/', '\\').Trim().TrimEnd('\\');

    /// <summary>Relative part of <paramref name="path"/> below <paramref name="root"/>, case-insensitive; null if outside.</summary>
    public static string? RelativeIfBelow(string root, string path)
    {
        var r = Normalize(root);
        var p = Normalize(path);
        if (p.Split('\\').Contains(".."))
        {
            return null;
        }
        if (p.Equals(r, StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }
        return p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase) ? p[(r.Length + 1)..] : null;
    }
}
