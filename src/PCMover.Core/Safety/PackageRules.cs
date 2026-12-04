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

    /// <summary>
    /// A task may only run program files of the package. The commands are read from the task XML itself, which is
    /// what Windows runs; COM handler actions are always external.
    /// </summary>
    public static bool TaskRunsPackagedFiles(string taskXml, string? sourceInstallLocation, HashSet<string> packaged)
    {
        if (sourceInstallLocation is null)
        {
            return false;
        }
        XDocument doc;
        try
        {
            doc = XDocument.Parse(taskXml);
        }
        catch (XmlException)
        {
            return false;
        }
        var actions = doc.Descendants().Where(e => e.Name.LocalName == "Actions").Elements().ToList();
        if (actions.Count == 0 || actions.Any(a => a.Name.LocalName != "Exec"))
        {
            return false;
        }
        foreach (var exec in actions)
        {
            var command = exec.Elements().FirstOrDefault(e => e.Name.LocalName == "Command")?.Value.Trim().Trim('"');
            if (string.IsNullOrEmpty(command))
            {
                return false;
            }
            var relative = WinPath.RelativeIfBelow(sourceInstallLocation, command);
            if (relative is null || !packaged.Contains(relative))
            {
                return false;
            }
        }
        return true;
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
