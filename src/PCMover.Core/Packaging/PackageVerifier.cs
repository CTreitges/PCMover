using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Core.Packaging;

/// <summary>
/// Checks a package before anything is written (threats T1, T2, T3, T4, T8): every file hash, every path,
/// every registry key, service and task command, the winget ID.
/// </summary>
public static class PackageVerifier
{
    public sealed record Report(IReadOnlyList<string> Errors, IReadOnlyList<string> BlockedRegistryKeys, IReadOnlyList<string> ExternalCommands)
    {
        public bool Ok => Errors.Count == 0;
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
        if (manifest.InstallRelativePath is not null && !PathGuard.IsSafeRelative(manifest.InstallRelativePath, out var installReason))
        {
            errors.Add($"Installationsordner „{manifest.InstallRelativePath}“: {installReason}");
        }

        foreach (var file in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!PathGuard.IsSafeRelative(file.TargetPath, out var reason))
            {
                errors.Add($"Ziel „{file.TargetPath}“: {reason}");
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

        foreach (var registryFile in manifest.RegistryFiles)
        {
            string path;
            try
            {
                path = PathGuard.Resolve(packageDirectory, registryFile);
            }
            catch (UnsafePackageException ex)
            {
                errors.Add(ex.Message);
                continue;
            }
            if (!File.Exists(path))
            {
                errors.Add($"Registry-Datei fehlt: {registryFile}");
                continue;
            }
            if (!await MetaHashMatchesAsync(manifest, registryFile, path, cancellationToken).ConfigureAwait(false))
            {
                errors.Add($"Prüfsumme falsch (Datei nach dem Export verändert): {registryFile}");
                continue;
            }
            var dump = ManifestStore.ReadJson<RegistryDump>(path);
            blocked.AddRange(dump.Keys.Where(k => !RegistryGuard.IsAllowed(k.Path, out _)).Select(k => RegistryGuard.Normalize(k.Path)));
        }
        foreach (var task in manifest.ScheduledTasks.Where(t => t.XmlFile.Length > 0 && PathGuard.IsSafeRelative(t.XmlFile, out _)))
        {
            var path = PathGuard.Resolve(packageDirectory, task.XmlFile);
            if (!File.Exists(path) || !await MetaHashMatchesAsync(manifest, task.XmlFile, path, cancellationToken).ConfigureAwait(false))
            {
                errors.Add($"Aufgaben-Datei fehlt oder wurde verändert: {task.XmlFile}");
            }
        }

        foreach (var service in manifest.Services)
        {
            if (!CommandGuard.IsInsideInstall(service.ExecutableRelativeToInstall))
            {
                external.Add($"Dienst {service.Name}");
            }
            if (service.ServiceType is 1 or 2)
            {
                errors.Add($"Treiber-Dienst {service.Name} kann nicht importiert werden");
            }
        }
        foreach (var task in manifest.ScheduledTasks)
        {
            if (task.ExternalExecutable is not null || !CommandGuard.IsInsideInstall(task.ExecutableRelativeToInstall))
            {
                external.Add($"Aufgabe {task.TaskPath}{task.Name}");
            }
            if (!PathGuard.IsSafeRelative(task.XmlFile, out var reason))
            {
                errors.Add($"Aufgabe {task.Name}: {reason}");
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
