using Microsoft.Win32;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Safety;

namespace PCMover.Windows;

/// <summary>
/// Collects everything that belongs to one program into an <see cref="ExportPlan"/>: install folder, AppData,
/// documents, registry, shortcuts, PATH, services and scheduled tasks.
/// </summary>
public sealed class WindowsExporter
{
    /// <summary>Keys below Software that are no vendor, so the search does not look for the program inside them.</summary>
    private static readonly string[] NoVendorKeys = ["Microsoft", "Classes", "Policies", "WOW6432Node", "Clients", "RegisteredApplications", "Wow6432Node"];

    private readonly IReadOnlyList<ServiceInfo> _services;
    private readonly IReadOnlyList<ScheduledTaskInfo> _tasks;

    public WindowsExporter(IReadOnlyList<ServiceInfo>? services = null, IReadOnlyList<ScheduledTaskInfo>? tasks = null)
    {
        _services = services ?? ServiceScanner.ReadAll();
        _tasks = tasks ?? ShellItems.ReadTasks();
    }

    public ExportPlan BuildPlan(ProgramInfo program)
    {
        if (program.Rating == Portability.Red)
        {
            throw new InvalidOperationException($"„{program.Name}“ ist rot markiert und wird nicht exportiert: {string.Join("; ", program.RatingReasons)}");
        }
        var keywords = ProgramKeywords.From(program.Name);
        var install = program.InstallLocationExists ? program.InstallLocation : null;
        var manifest = new PackageManifest
        {
            ProgramName = program.Name,
            DisplayVersion = program.DisplayVersion,
            Publisher = program.Publisher,
            WingetId = program.WingetId,
            InstallLocation = program.InstallLocation,
            ExportDate = DateTimeOffset.Now,
            SourceMachine = Environment.MachineName,
            ExporterVersion = typeof(WindowsExporter).Assembly.GetName().Version?.ToString(3),
            Rating = program.Rating,
            RatingReasons = program.RatingReasons,
        };
        var sources = new List<SourceItem>();

        if (install is not null && WindowsRoots.InstallFolderProblem(install) is not null)
        {
            // The import would refuse the whole package because of this folder (OneDrive below AppData\Local\Microsoft,
            // PowerShell in ProgramData\Package Cache). Without it winget installs the program again.
            install = null;
        }
        if (install is not null)
        {
            var (root, relative, _) = WindowsRoots.Split(install);
            manifest.InstallRoot = root;
            manifest.InstallRelativePath = relative;
            sources.Add(new SourceItem(root, install, relative, FileKind.Program));
        }

        foreach (var root in new[] { KnownRoot.RoamingAppData, KnownRoot.LocalAppData, KnownRoot.LocalLowAppData })
        {
            foreach (var folder in MatchingFolders(WindowsRoots.Resolve(root), keywords, appData: true))
            {
                // The install folder itself may lie in LocalAppData (per-user installs); it is already a source.
                if (install is not null && PathGuard.RelativeIfBelow(folder, install) is not null)
                {
                    continue;
                }
                if (install is not null && PathGuard.RelativeIfBelow(install, folder) is not null)
                {
                    continue;
                }
                sources.Add(new SourceItem(root, folder, Path.GetRelativePath(WindowsRoots.Resolve(root), folder), FileKind.Settings));
            }
        }
        foreach (var folder in MatchingFolders(WindowsRoots.Resolve(KnownRoot.Documents), keywords, appData: false))
        {
            sources.Add(new SourceItem(KnownRoot.Documents, folder, Path.GetFileName(folder), FileKind.Document));
        }
        foreach (var link in ShellItems.FindShortcuts(keywords, install))
        {
            sources.Add(new SourceItem(link.Root, link.Path, link.RelativePath, FileKind.Shortcut));
        }

        var registry = new RegistryDump();
        var registryRoots = FindRegistryKeys(keywords, install, program.UninstallKey);
        manifest.RegistryRoots = registryRoots;
        foreach (var key in registryRoots)
        {
            RegistryIo.ExportTree(key, registry);
        }

        if (install is not null)
        {
            AddPathEntries(manifest, install);
            AddServices(manifest, install);
        }
        var taskXml = AddTasks(manifest, keywords, install);

        return new ExportPlan { Manifest = manifest, Sources = sources, Registry = registry, TaskXml = taskXml };
    }

    /// <param name="appData">AppData: also look one level deeper (vendor\program), but not into the folders many programs share. Otherwise Documents.</param>
    internal static IEnumerable<string> MatchingFolders(string root, ProgramKeywords keywords, bool appData)
    {
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            yield break;
        }
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var child in Directory.EnumerateDirectories(root, "*", options))
        {
            var name = Path.GetFileName(child);
            if (appData ? PackageRules.IsSharedAppDataFolder(name) : PackageRules.IsWindowsPowerShellFolder(name))
            {
                continue;
            }
            if (keywords.Matches(name))
            {
                yield return child;
            }
            else if (appData)
            {
                foreach (var grandchild in Directory.EnumerateDirectories(child, "*", options))
                {
                    if (keywords.Matches(Path.GetFileName(grandchild)) && !PackageRules.IsSharedAppDataFolder(Path.GetFileName(grandchild)))
                    {
                        yield return grandchild;
                    }
                }
            }
        }
    }

    private static List<string> FindRegistryKeys(ProgramKeywords keywords, string? install, string? uninstallKey)
    {
        var keys = new List<string>();
        (RegistryKey Root, string Prefix)[] softwareRoots =
        [
            (Registry.CurrentUser, @"HKCU\Software"),
            (RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64), @"HKLM\Software"),
            (RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64), @"HKLM\Software\WOW6432Node"),
        ];
        foreach (var (root, prefix) in softwareRoots)
        {
            using var software = root.OpenSubKey(prefix[(prefix.IndexOf('\\') + 1)..]);
            if (software is null)
            {
                continue;
            }
            foreach (var child in software.GetSubKeyNames())
            {
                if (keywords.Matches(child))
                {
                    keys.Add($@"{prefix}\{child}");
                    continue;
                }
                if (NoVendorKeys.Contains(child, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }
                using var vendor = software.OpenSubKey(child);
                foreach (var grandchild in vendor?.GetSubKeyNames() ?? [])
                {
                    if (keywords.Matches(grandchild))
                    {
                        keys.Add($@"{prefix}\{child}\{grandchild}");
                    }
                }
            }
        }
        if (uninstallKey is not null)
        {
            keys.Add(uninstallKey);
        }
        if (install is not null && Directory.Exists(install))
        {
            // File associations of the program's own executables (HKCR\Applications\foo.exe).
            var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true };
            foreach (var exe in Directory.EnumerateFiles(install, "*.exe", options).Take(5))
            {
                var name = Path.GetFileName(exe);
                using var app = Registry.ClassesRoot.OpenSubKey($@"Applications\{name}");
                if (app is not null)
                {
                    keys.Add($@"HKCR\Applications\{name}");
                }
            }
        }
        return keys;
    }

    private static void AddPathEntries(PackageManifest manifest, string install)
    {
        foreach (var (scope, target) in new[] { ("Machine", EnvironmentVariableTarget.Machine), ("User", EnvironmentVariableTarget.User) })
        {
            var value = Environment.GetEnvironmentVariable("Path", target) ?? "";
            foreach (var entry in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var relative = PathGuard.RelativeIfBelow(install, Environment.ExpandEnvironmentVariables(entry.Trim('"')));
                if (relative is null || manifest.PathEntries.Any(p => p.RelativeToInstall == relative && p.Scope == scope))
                {
                    continue;
                }
                var packed = new PathEntry { Scope = scope, RelativeToInstall = relative.Replace('/', '\\') };
                if (PackageRules.CheckPathEntry(manifest, packed) is null)
                {
                    manifest.PathEntries.Add(packed);
                }
            }
        }
    }

    private void AddServices(PackageManifest manifest, string install)
    {
        foreach (var service in _services)
        {
            var relative = PathGuard.RelativeIfBelow(install, service.Executable);
            if (relative is null || ServiceScanner.IsDriver(service.Type))
            {
                continue;
            }
            manifest.Services.Add(new ServiceEntry
            {
                Name = service.Name,
                DisplayName = service.DisplayName,
                ExecutableRelativeToInstall = relative,
                Arguments = service.Arguments,
                Account = service.Account,
                StartMode = ServiceScanner.StartModeName(service.Start),
                ServiceType = service.Type,
            });
        }
    }

    private Dictionary<string, string> AddTasks(PackageManifest manifest, ProgramKeywords keywords, string? install)
    {
        var xml = new Dictionary<string, string>();
        foreach (var task in _tasks)
        {
            var inside = install is null ? null : task.Executables.Select(e => PathGuard.RelativeIfBelow(install, e)).FirstOrDefault(r => r is not null);
            if (inside is null && !keywords.MentionedIn(task.Name + ".x"))
            {
                continue;
            }
            if (xml.ContainsKey(task.Name))
            {
                continue;
            }
            manifest.ScheduledTasks.Add(new TaskEntry
            {
                Name = task.Name,
                TaskPath = task.Folder,
                ExecutableRelativeToInstall = inside,
                ExternalExecutable = inside is null ? task.Executables.FirstOrDefault() : null,
            });
            xml[task.Name] = task.Xml;
        }
        return xml;
    }
}
