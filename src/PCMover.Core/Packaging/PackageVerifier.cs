using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Core.Packaging;

/// <summary>
/// Checks a package before anything is written (threats T1–T4, T8): every file hash, every path and its place,
/// every registry key against the program's own registry roots, the commands of services and tasks against the
/// package's program files, the winget ID.
/// </summary>
public static class PackageVerifier
{
    /// <param name="ExternalCommands">Services ("Dienst X") and tasks ("Aufgabe \Path\Name") that run something
    /// other than a program file of the package; the import creates them only with explicit permission.</param>
    public sealed record Report(IReadOnlyList<string> Errors, IReadOnlyList<string> BlockedRegistryKeys, IReadOnlyList<string> ExternalCommands)
    {
        public bool Ok => Errors.Count == 0;

        public static string ServiceLabel(ServiceEntry service) => $"Dienst {service.Name}";

        public static string TaskLabel(TaskEntry task) => $"Aufgabe {task.TaskPath}{task.Name}";
    }

    public static async Task<Report> VerifyAsync(string packageDirectory, PackageManifest manifest, Action<long>? onBytes, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var blocked = new List<string>();
        var external = new List<string>();

        if (manifest.WingetId is not null && !CommandGuard.IsValidWingetId(manifest.WingetId))
        {
            errors.Add($"ungültige winget-ID „{manifest.WingetId}“");
        }
        if (PackageRules.CheckInstallFolder(manifest) is { } installError)
        {
            errors.Add(installError);
        }

        foreach (var file in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!PathGuard.IsSafeRelative(file.TargetPath, out var reason))
            {
                errors.Add($"Ziel „{file.TargetPath}“: {reason}");
                continue;
            }
            if (PackageRules.CheckFilePlace(manifest, file) is { } placeError)
            {
                errors.Add(placeError);
                continue;
            }
            string source;
            try
            {
                source = PathGuard.Resolve(packageDirectory, file.PackagePath);
            }
            catch (UnsafePackageException ex)
            {
                errors.Add(ex.Message);
                continue;
            }
            if (!File.Exists(source))
            {
                errors.Add($"Datei fehlt im Paket: {file.PackagePath}");
                continue;
            }
            var info = new FileInfo(source);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                errors.Add($"Verknüpfung (Reparse-Point) im Paket nicht erlaubt: {file.PackagePath}");
                continue;
            }
            if (info.Length != file.Size)
            {
                errors.Add($"Größe geändert: {file.PackagePath}");
                onBytes?.Invoke(file.Size);
                continue;
            }
            var hash = await FileCopier.HashAsync(source, onBytes, cancellationToken).ConfigureAwait(false);
            if (!hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"Prüfsumme falsch (Datei nach dem Export verändert): {file.PackagePath}");
            }
        }

        foreach (var root in manifest.RegistryRoots)
        {
            if (!RegistryGuard.IsAllowedRoot(root, out var reason))
            {
                blocked.Add($"{RegistryGuard.Normalize(root)} ({reason})");
            }
        }
        foreach (var registryFile in manifest.RegistryFiles)
        {
            var path = ResolveMetaFile(packageDirectory, manifest, registryFile, errors);
            if (path is null)
            {
                continue;
            }
            if (!await MetaHashMatchesAsync(manifest, registryFile, path, cancellationToken).ConfigureAwait(false))
            {
                errors.Add($"Prüfsumme falsch (Datei nach dem Export verändert): {registryFile}");
                continue;
            }
            var dump = ManifestStore.ReadJson<RegistryDump>(path);
            blocked.AddRange(dump.Keys
                .Where(k => !RegistryGuard.IsAllowed(k.Path, manifest.RegistryRoots, out _))
                .Select(k => RegistryGuard.Normalize(k.Path)));
        }

        var packaged = PackageRules.PackagedProgramFiles(manifest);
        foreach (var service in manifest.Services)
        {
            if (service.ServiceType is 1 or 2)
            {
                errors.Add($"Treiber-Dienst {service.Name} kann nicht importiert werden");
            }
            else if (!PackageRules.ServiceRunsPackagedFile(service, packaged))
            {
                external.Add(Report.ServiceLabel(service));
            }
        }
        foreach (var task in manifest.ScheduledTasks)
        {
            if (task.XmlFile.Length == 0)
            {
                continue;
            }
            if (!PathGuard.IsSafeRelative(task.XmlFile, out var reason))
            {
                errors.Add($"Aufgabe {task.Name}: {reason}");
                continue;
            }
            var path = ResolveMetaFile(packageDirectory, manifest, task.XmlFile, errors);
            if (path is null)
            {
                continue;
            }
            if (!await MetaHashMatchesAsync(manifest, task.XmlFile, path, cancellationToken).ConfigureAwait(false))
            {
                errors.Add($"Aufgaben-Datei wurde verändert: {task.XmlFile}");
                continue;
            }
            var xml = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            if (!PackageRules.TaskRunsPackagedFiles(xml, manifest.InstallLocation, packaged))
            {
                external.Add(Report.TaskLabel(task));
            }
        }
        foreach (var entry in manifest.PathEntries)
        {
            if (!PathGuard.IsSafeRelative(entry.RelativeToInstall, out var reason))
            {
                errors.Add($"PATH-Eintrag „{entry.RelativeToInstall}“: {reason}");
            }
        }
        return new Report(errors, blocked, external);
    }

    private static string? ResolveMetaFile(string packageDirectory, PackageManifest manifest, string relative, List<string> errors)
    {
        try
        {
            var path = PathGuard.Resolve(packageDirectory, relative);
            if (File.Exists(path))
            {
                return path;
            }
            errors.Add($"Datei fehlt im Paket: {relative}");
        }
        catch (UnsafePackageException ex)
        {
            errors.Add(ex.Message);
        }
        return null;
    }

    private static async Task<bool> MetaHashMatchesAsync(PackageManifest manifest, string relative, string path, CancellationToken cancellationToken)
    {
        if (!manifest.MetaFileHashes.TryGetValue(relative, out var expected))
        {
            return false;
        }
        var actual = await FileCopier.HashAsync(path, null, cancellationToken).ConfigureAwait(false);
        return actual.Equals(expected, StringComparison.OrdinalIgnoreCase);
    }
}
