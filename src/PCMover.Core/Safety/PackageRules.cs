using System.Xml;
using System.Xml.Linq;
using PCMover.Core.Model;

namespace PCMover.Core.Safety;

/// <summary>
/// Rules that tie what an import may write or run to what the package really contains (threats T2, T4):
/// the install folder must be a program folder, program files and system-drive files must lie inside it, and
/// services and tasks may only run executables that are program files of the package.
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

    private const string StartMenuBelowRoamingAppData = @"Microsoft\Windows\Start Menu";
    private const string AutostartBelowStartMenu = @"Programs\Startup";

    public static string? CheckInstallFolder(PackageManifest manifest)
    {
        if (manifest.InstallRoot is null)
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
        return null;
    }

    /// <summary>
    /// True if the target lies in an autostart folder, of the user or of all users: Windows runs what lies there at
    /// every logon. The user's Start Menu is reachable through two roots, StartMenu and RoamingAppData.
    /// </summary>
    public static bool IsAutostartTarget(KnownRoot root, string targetPath)
    {
        var belowStartMenu = root switch
        {
            KnownRoot.StartMenu or KnownRoot.CommonStartMenu => targetPath,
            KnownRoot.RoamingAppData => WinPath.RelativeIfBelow(StartMenuBelowRoamingAppData, targetPath),
            _ => null,
        };
        return belowStartMenu is not null && WinPath.RelativeIfBelow(AutostartBelowStartMenu, belowStartMenu) is not null;
    }

    /// <summary>
    /// Program files and every file on the system drive must lie inside the install folder. An autostart folder takes
    /// nothing but Start Menu links (.lnk), the counterpart to the registry lock for Run keys (threat T3): a settings
    /// file there would be written even with "settings only".
    /// </summary>
    public static string? CheckFilePlace(PackageManifest manifest, PackageFile file)
    {
        if (IsAutostartTarget(file.Root, file.TargetPath) && !IsStartMenuLink(file))
        {
            return $"Datei „{file.Root}\\{file.TargetPath}“ liegt im Autostart-Ordner; dort sind nur Verknüpfungen (.lnk) aus dem Startmenü erlaubt";
        }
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

    /// <summary>A shortcut as the export takes it from the Start Menu (ShellItems.FindShortcuts); "settings only" never writes it.</summary>
    private static bool IsStartMenuLink(PackageFile file) =>
        file.Kind == FileKind.Shortcut
        && file.Root is (KnownRoot.StartMenu or KnownRoot.CommonStartMenu)
        && file.TargetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

    /// <summary>Program files of the package, relative to the install folder (e.g. bin\app.exe).</summary>
    public static HashSet<string> PackagedProgramFiles(PackageManifest manifest)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (manifest.InstallRoot is null || manifest.InstallRelativePath is null)
        {
            return result;
        }
        foreach (var file in manifest.Files.Where(f => f.Kind == FileKind.Program && f.Root == manifest.InstallRoot))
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
    /// (review round 2). COM handler actions are never allowed; the user ID of the source PC is removed.
    /// </summary>
    public static string? PrepareTaskXml(string taskXml, string? sourceInstallLocation, string targetInstallDirectory, HashSet<string> packaged)
    {
        if (sourceInstallLocation is null)
        {
            return null;
        }
        XDocument doc;
        try
        {
            doc = XDocument.Parse(taskXml, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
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
            var commandElement = exec.Elements().FirstOrDefault(e => e.Name.LocalName == "Command");
            var command = commandElement?.Value.Trim().Trim('"');
            if (commandElement is null || string.IsNullOrEmpty(command) || command.Contains('%'))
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
        doc.Descendants().Where(e => e.Name.LocalName == "UserId").Remove();
        return doc.Declaration is null ? doc.ToString(SaveOptions.DisableFormatting) : doc.Declaration + doc.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>Task folder and name: no \Microsoft\ folders (Windows' own tasks), no path tricks in the name.</summary>
    public static string? CheckTaskPlace(TaskEntry task)
    {
        var folder = task.TaskPath.Replace('/', '\\');
        if (!folder.StartsWith('\\') || folder.Split('\\').Any(s => s is ".." or "."))
        {
            return $"Aufgabenordner „{task.TaskPath}“ ist ungültig";
        }
        if (folder.StartsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase))
        {
            return $"Aufgabenordner „{task.TaskPath}“ gehört Windows";
        }
        if (task.Name.Length == 0 || task.Name.IndexOfAny(['\\', '/', '"', '<', '>', '|', ':', '*', '?']) >= 0 || task.Name.Trim() != task.Name)
        {
            return $"Aufgabenname „{task.Name}“ ist ungültig";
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
                .Any(v => v.Name.Equals("DisplayName", StringComparison.OrdinalIgnoreCase) && v.Data.Trim().Equals(manifest.ProgramName.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        return ProgramKeywords.From(manifest.ProgramName).Matches(last);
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
