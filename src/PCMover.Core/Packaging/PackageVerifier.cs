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
    /// <param name="RegistryDumps">The checked registry dumps; the import writes these, it does not read the files again.</param>
    /// <param name="ProgramRegistryRoots">Manifest roots that belong to this program; keys outside them are blocked.</param>
    /// <param name="TaskXml">Checked task XML per task label, as read once from the package.</param>
    /// <param name="BlockedFiles">Files the import leaves out because of their place (<see cref="PackageRules.BlockedPlace"/>), each with its reason.</param>
    /// <param name="ProgramFiles">Program files of the package (<see cref="PackageRules.PackagedProgramFiles"/>) the commands were checked against.</param>
    public sealed record Report(
        IReadOnlyList<string> Errors,
        IReadOnlyList<string> BlockedRegistryKeys,
        IReadOnlyList<string> ExternalCommands,
        IReadOnlyList<RegistryDump> RegistryDumps,
        IReadOnlyList<string> ProgramRegistryRoots,
        IReadOnlyDictionary<string, string> TaskXml,
        IReadOnlyList<string> BlockedFiles,
        HashSet<string> ProgramFiles)
    {
        // Both name paths and other text of the package.
        public IReadOnlyList<string> Errors { get; } = [.. Errors.Select(ReportText.OneLine)];

        public IReadOnlyList<string> BlockedFiles { get; } = [.. BlockedFiles.Select(ReportText.OneLine)];

        public bool Ok => Errors.Count == 0;

        public static string ServiceLabel(ServiceEntry service) => $"Dienst {service.Name}";

        public static string TaskLabel(TaskEntry task) => $"Aufgabe {task.TaskPath}{task.Name}";
    }

    /// <param name="resolveRoot">Where the roots are on this PC: some places are only recognized there (junctions).</param>
    public static async Task<Report> VerifyAsync(string packageDirectory, PackageManifest manifest, Func<KnownRoot, string> resolveRoot, Action<long>? onBytes, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var blocked = new List<string>();
        var external = new List<string>();
        var blockedFiles = new List<string>();

        if (manifest.WingetId is not null && !CommandGuard.IsValidWingetId(manifest.WingetId))
        {
            errors.Add($"ungültige winget-ID „{manifest.WingetId}“");
        }
        if (PackageRules.CheckInstallFolder(manifest, resolveRoot) is { } installError)
        {
            errors.Add(installError);
        }

        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!PathGuard.IsSafeRelative(file.TargetPath, out var reason))
            {
                errors.Add($"Ziel „{file.TargetPath}“: {reason}");
                continue;
            }
            // The export names every target once. A second entry could be written while the log, which keeps one line per
            // target, says the first one was blocked.
            if (!targets.Add($"{WinPath.Normalize(resolveRoot(file.Root))}\\{WinPath.Normalize(file.TargetPath)}"))
            {
                errors.Add($"Ziel „{file.Root}\\{file.TargetPath}“ steht mehrfach im Paket");
                continue;
            }
            if (PackageRules.CheckFilePlace(manifest, file) is { } placeError)
            {
                errors.Add(placeError);
                continue;
            }
            if (PackageRules.BlockedPlace(manifest, file, resolveRoot) is { } blockedReason)
            {
                // Not an error: the import leaves this file out (FileRestorer) and the rest of the package is fine.
                // After CheckFilePlace, so a target outside the install folder still rejects the package.
                blockedFiles.Add($"{file.Root}\\{file.TargetPath} ({blockedReason})");
                onBytes?.Invoke(file.Size);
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

        // Registry and task files are read once: the checked bytes are the bytes the import uses (no second read).
        var dumps = new List<RegistryDump>();
        foreach (var registryFile in manifest.RegistryFiles)
        {
            var content = await ReadVerifiedAsync(packageDirectory, manifest, registryFile, errors, cancellationToken).ConfigureAwait(false);
            if (content is not null)
            {
                dumps.Add(System.Text.Json.JsonSerializer.Deserialize<RegistryDump>(content, ManifestStore.JsonOptions) ?? new RegistryDump());
            }
        }
        var packaged = PackageRules.PackagedProgramFiles(manifest, resolveRoot);
        var programRoots = new List<string>();
        foreach (var root in manifest.RegistryRoots)
        {
            if (PackageRules.RootBelongsToProgram(root, manifest, dumps, packaged))
            {
                programRoots.Add(RegistryGuard.Normalize(root));
            }
        }
        foreach (var dump in dumps)
        {
            blocked.AddRange(dump.Keys
                .Where(k => !RegistryGuard.IsAllowed(k.Path, programRoots, out _))
                .Select(k => RegistryGuard.Normalize(k.Path)));
        }

        var serviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var service in manifest.Services)
        {
            if (ReportText.HasHidden(service.Name))
            {
                errors.Add($"Dienst „{ReportText.Printable(service.Name)}“: ungültiges Zeichen im Namen");
                continue;
            }
            // As with the files above: the log keeps one line per service, so it would name the first entry only.
            if (!serviceNames.Add(service.Name))
            {
                errors.Add($"Dienst {service.Name} steht mehrfach im Paket");
                continue;
            }
            if (service.ServiceType is 1 or 2)
            {
                errors.Add($"Treiber-Dienst {service.Name} kann nicht importiert werden");
            }
            else if (!PackageRules.ServiceRunsPackagedFile(service, packaged))
            {
                external.Add(Report.ServiceLabel(service));
            }
        }
        var taskXml = new Dictionary<string, string>();
        foreach (var task in manifest.ScheduledTasks)
        {
            if (task.XmlFile.Length == 0)
            {
                continue;
            }
            if (PackageRules.CheckTaskPlace(task) is { } placeError)
            {
                errors.Add(placeError);
                continue;
            }
            if (!PathGuard.IsSafeRelative(task.XmlFile, out var reason))
            {
                errors.Add($"Aufgabe {task.Name}: {reason}");
                continue;
            }
            var xml = await ReadVerifiedAsync(packageDirectory, manifest, task.XmlFile, errors, cancellationToken).ConfigureAwait(false);
            if (xml is null)
            {
                continue;
            }
            taskXml[Report.TaskLabel(task)] = xml;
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
        return new Report(errors, blocked, external, dumps, programRoots, taskXml, blockedFiles, packaged);
    }

    /// <summary>Reads a registry or task file once and returns its text only if its hash matches the manifest.</summary>
    private static async Task<string?> ReadVerifiedAsync(string packageDirectory, PackageManifest manifest, string relative, List<string> errors, CancellationToken cancellationToken)
    {
        var path = ResolveMetaFile(packageDirectory, manifest, relative, errors);
        if (path is null)
        {
            return null;
        }
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        var actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        if (!manifest.MetaFileHashes.TryGetValue(relative, out var expected) || !actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"Prüfsumme falsch (Datei nach dem Export verändert): {relative}");
            return null;
        }
        return new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true).ReadToEnd();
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
}
