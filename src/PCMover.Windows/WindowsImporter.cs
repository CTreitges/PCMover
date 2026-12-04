using System.Security.Principal;
using System.Text;
using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Safety;

namespace PCMover.Windows;

public sealed class ImportOptions
{
    /// <summary>Asked once per program that is already installed; the GUI shows a dialog, the CLI uses a fixed answer.</summary>
    public Func<PackageManifest, Task<ConflictChoice>> ResolveConflict { get; init; } = _ => Task.FromResult(ConflictChoice.Skip);

    public bool UseWinget { get; init; } = true;

    /// <summary>If winget fails: copy the program folder from the package instead.</summary>
    public bool FallbackToCopy { get; init; } = true;

    /// <summary>Services and tasks that run programs outside the install folder (threat T4).</summary>
    public bool AllowExternalCommands { get; init; }

    public string BackupRoot { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PCMover_Backups");

    /// <summary>Installed programs on this PC; scanned once per import run.</summary>
    public IReadOnlyList<ProgramInfo> InstalledPrograms { get; init; } = [];
}

public sealed record ImportOutcome(
    string Program,
    ConflictChoice Choice,
    bool InstalledByWinget,
    int FilesRestored,
    int FilesBackedUp,
    int RegistryKeys,
    IReadOnlyList<string> BlockedRegistryKeys,
    IReadOnlyList<string> Notes,
    string BackupDirectory);

/// <summary>
/// Imports one package: check everything first, then winget or file copy, settings, registry, PATH, services
/// and tasks. Writes nothing before the package check passed; backs up what it overwrites.
/// </summary>
public static class WindowsImporter
{
    private const long WingetStepBytes = 64L * 1024 * 1024;

    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static async Task<ImportOutcome> ImportAsync(string packageDirectory, ImportOptions options, JobContext context, OperationLog log)
    {
        var token = context.CancellationToken;
        var manifest = ManifestStore.Load(packageDirectory);
        var fileBytes = manifest.Files.Sum(f => f.Size);
        context.Total(fileBytes * 2 + (manifest.WingetId is null ? 0 : WingetStepBytes));

        // Skipping writes nothing, so it needs no package check; everything else is checked before the first write.
        var installed = ProgramScanner.Find(options.InstalledPrograms, manifest.ProgramName, manifest.WingetId);
        var choice = installed is null ? ConflictChoice.Install : await options.ResolveConflict(manifest).ConfigureAwait(false);
        if (choice == ConflictChoice.Skip)
        {
            log.Write(LogEvent.Skipped, manifest.ProgramName, "schon installiert, übersprungen");
            return new ImportOutcome(manifest.ProgramName, choice, false, 0, 0, 0, [], ["schon installiert, übersprungen"], "");
        }

        context.Phase("Paket prüfen");
        var report = await PackageVerifier.VerifyAsync(packageDirectory, manifest, context.Done, token).ConfigureAwait(false);
        if (!report.Ok)
        {
            foreach (var error in report.Errors)
            {
                log.Write(LogEvent.Blocked, error);
            }
            throw new UnsafePackageException($"Paket abgelehnt: {report.Errors[0]}{(report.Errors.Count > 1 ? $" (+{report.Errors.Count - 1} weitere)" : "")}");
        }

        var backupDirectory = Path.Combine(options.BackupRoot, $"{PackageWriter.SafeFolderName(manifest.ProgramName)}_{DateTime.Now:yyyyMMdd_HHmmss}");
        var notes = new List<string>();

        var isAdmin = IsAdministrator();
        var needsAdmin = choice != ConflictChoice.SettingsOnly
            && (manifest.Services.Count > 0 || manifest.ScheduledTasks.Count > 0
                || manifest.InstallRoot is KnownRoot.ProgramFiles or KnownRoot.ProgramFilesX86 or KnownRoot.SystemDrive
                || manifest.PathEntries.Any(p => p.Scope == "Machine"));
        if (needsAdmin && !isAdmin)
        {
            throw new UnauthorizedAccessException("Für diesen Import sind Administratorrechte nötig (Programme-Ordner, Dienste, Aufgaben oder System-PATH). Bitte PCMover als Administrator starten.");
        }

        var installedByWinget = false;
        if (manifest.WingetId is not null && FileRestorer.IncludesProgramFiles(choice) && options.UseWinget)
        {
            context.Phase("winget installiert");
            var (ok, message) = await WingetClient.InstallAsync(manifest.WingetId, force: choice == ConflictChoice.Replace, token).ConfigureAwait(false);
            log.Write(ok ? LogEvent.Info : LogEvent.Failed, $"winget {manifest.WingetId}", message);
            context.Done(WingetStepBytes);
            installedByWinget = ok;
            if (!ok)
            {
                var hasProgramFiles = manifest.Files.Any(f => f.Kind == FileKind.Program);
                if (!options.FallbackToCopy || !hasProgramFiles)
                {
                    throw new InvalidOperationException($"{message}. Kein Datei-Klon möglich oder nicht erlaubt.");
                }
                notes.Add($"{message} — Programmordner wird stattdessen kopiert");
            }
        }

        context.Phase("Dateien kopieren");
        var (restored, backedUp) = await FileRestorer.RestoreAsync(packageDirectory, manifest, WindowsRoots.Resolve, choice,
            Path.Combine(backupDirectory, "files"), context, log, installedByWinget).ConfigureAwait(false);

        context.Phase("Registry");
        var registryBackup = new RegistryDump();
        var written = 0;
        var blocked = new List<string>();
        foreach (var registryFile in manifest.RegistryFiles)
        {
            var dump = ManifestStore.ReadJson<RegistryDump>(PathGuard.Resolve(packageDirectory, registryFile));
            var settingsOnly = installedByWinget || choice == ConflictChoice.SettingsOnly;
            var (count, blockedKeys) = RegistryIo.Import(dump, key => IncludeKey(key, settingsOnly), isAdmin, registryBackup);
            written += count;
            blocked.AddRange(blockedKeys);
        }
        foreach (var key in blocked)
        {
            log.Write(LogEvent.Blocked, key, "gesperrter Registry-Schlüssel");
        }
        if (registryBackup.Keys.Count > 0)
        {
            ManifestStore.WriteJsonAtomic(Path.Combine(backupDirectory, "registry_backup.json"), registryBackup);
        }
        log.Write(LogEvent.Info, $"{manifest.ProgramName} Registry", $"{written} Schlüssel geschrieben, {blocked.Count} gesperrt");

        if (choice != ConflictChoice.SettingsOnly)
        {
            var installDirectory = ResolveInstallDirectory(manifest, installedByWinget);
            if (installDirectory is not null)
            {
                AddPathEntries(manifest, installDirectory, backupDirectory, isAdmin, log, notes);
                if (!installedByWinget)
                {
                    await CreateServicesAsync(manifest, installDirectory, options, log, notes, token).ConfigureAwait(false);
                    await RegisterTasksAsync(packageDirectory, manifest, choice, options, log, notes, token).ConfigureAwait(false);
                }
            }
        }

        return new ImportOutcome(manifest.ProgramName, choice, installedByWinget, restored, backedUp, written, blocked, notes,
            Directory.Exists(backupDirectory) ? backupDirectory : "");
    }

    /// <summary>After winget or with "settings only" only user settings are written: no machine keys, no uninstall entry.</summary>
    internal static bool IncludeKey(string key, bool settingsOnly) =>
        !settingsOnly
        || (key.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase)
            && !key.Contains(@"\CurrentVersion\Uninstall\", StringComparison.OrdinalIgnoreCase));

    private static string? ResolveInstallDirectory(PackageManifest manifest, bool installedByWinget)
    {
        if (installedByWinget)
        {
            // winget may install somewhere else than on the source PC; use where it went.
            var now = ProgramScanner.Scan([], []);
            var found = ProgramScanner.Find(now, manifest.ProgramName, null);
            if (found?.InstallLocation is not null && Directory.Exists(found.InstallLocation))
            {
                return found.InstallLocation;
            }
        }
        return manifest.InstallRoot is null || manifest.InstallRelativePath is null
            ? null
            : PathGuard.Resolve(WindowsRoots.Resolve(manifest.InstallRoot.Value), manifest.InstallRelativePath);
    }

    private static void AddPathEntries(PackageManifest manifest, string installDirectory, string backupDirectory, bool isAdmin, OperationLog log, List<string> notes)
    {
        foreach (var group in manifest.PathEntries.GroupBy(p => p.Scope))
        {
            var target = group.Key == "Machine" ? EnvironmentVariableTarget.Machine : EnvironmentVariableTarget.User;
            if (target == EnvironmentVariableTarget.Machine && !isAdmin)
            {
                notes.Add("System-PATH nicht geändert: keine Administratorrechte");
                continue;
            }
            var current = Environment.GetEnvironmentVariable("Path", target) ?? "";
            var entries = current.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
            var added = 0;
            foreach (var entry in group)
            {
                var path = PathGuard.Resolve(installDirectory, entry.RelativeToInstall);
                if (!entries.Any(e => string.Equals(Path.TrimEndingDirectorySeparator(e.Trim('"')), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase)))
                {
                    entries.Add(path);
                    added++;
                }
            }
            if (added == 0)
            {
                continue;
            }
            Directory.CreateDirectory(backupDirectory);
            File.WriteAllText(Path.Combine(backupDirectory, $"PATH_{group.Key}_vorher.txt"), current, Encoding.UTF8);
            // Only appends: every entry that was there before stays, in the same order.
            Environment.SetEnvironmentVariable("Path", string.Join(';', entries), target);
            log.Write(LogEvent.Copied, $"PATH {group.Key}", $"{added} Einträge ergänzt");
        }
    }

    private static async Task CreateServicesAsync(PackageManifest manifest, string installDirectory, ImportOptions options, OperationLog log, List<string> notes, CancellationToken token)
    {
        var existing = ServiceScanner.ReadAll().Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var service in manifest.Services)
        {
            if (!CommandGuard.IsInsideInstall(service.ExecutableRelativeToInstall) && !options.AllowExternalCommands)
            {
                log.Write(LogEvent.Blocked, $"Dienst {service.Name}", "Befehl außerhalb des Programmordners");
                notes.Add($"Dienst {service.Name} nicht angelegt: Befehl außerhalb des Programmordners");
                continue;
            }
            if (existing.Contains(service.Name))
            {
                log.Write(LogEvent.Skipped, $"Dienst {service.Name}", "existiert schon");
                continue;
            }
            var exe = PathGuard.Resolve(installDirectory, service.ExecutableRelativeToInstall);
            var binPath = $"\"{exe}\"{(string.IsNullOrWhiteSpace(service.Arguments) ? "" : " " + service.Arguments)}";
            var create = await ProcessRunner.RunAsync("sc.exe",
                ["create", service.Name, "binPath=", binPath, "start=", service.StartMode, "DisplayName=", service.DisplayName ?? service.Name],
                token, TimeSpan.FromMinutes(1)).ConfigureAwait(false);
            if (create.ExitCode != 0)
            {
                log.Write(LogEvent.Failed, $"Dienst {service.Name}", create.Output.Trim());
                notes.Add($"Dienst {service.Name} nicht angelegt (sc {create.ExitCode})");
                continue;
            }
            log.Write(LogEvent.Copied, $"Dienst {service.Name}", $"Start {service.StartMode}");
            if (service.StartMode == "auto")
            {
                var start = await ProcessRunner.RunAsync("sc.exe", ["start", service.Name], token, TimeSpan.FromMinutes(1)).ConfigureAwait(false);
                if (start.ExitCode != 0)
                {
                    notes.Add($"Dienst {service.Name} angelegt, Start fehlgeschlagen (sc {start.ExitCode}); nach Neustart erneut prüfen");
                }
            }
        }
    }

    private static async Task RegisterTasksAsync(string packageDirectory, PackageManifest manifest, ConflictChoice choice, ImportOptions options, OperationLog log, List<string> notes, CancellationToken token)
    {
        foreach (var task in manifest.ScheduledTasks.Where(t => t.XmlFile.Length > 0))
        {
            var external = task.ExternalExecutable is not null || !CommandGuard.IsInsideInstall(task.ExecutableRelativeToInstall);
            if (external && !options.AllowExternalCommands)
            {
                log.Write(LogEvent.Blocked, $"Aufgabe {task.TaskPath}{task.Name}", "Befehl außerhalb des Programmordners");
                notes.Add($"Aufgabe {task.Name} nicht angelegt: Befehl außerhalb des Programmordners");
                continue;
            }
            var xml = ShellItems.PrepareTaskXmlForImport(await File.ReadAllTextAsync(PathGuard.Resolve(packageDirectory, task.XmlFile), token).ConfigureAwait(false));
            var temp = Path.Combine(Path.GetTempPath(), $"pcmover_task_{Guid.NewGuid():N}.xml");
            await File.WriteAllTextAsync(temp, xml, Encoding.Unicode, token).ConfigureAwait(false);
            try
            {
                List<string> arguments = ["/create", "/tn", task.TaskPath.TrimEnd('\\') + "\\" + task.Name, "/xml", temp];
                if (choice == ConflictChoice.Replace)
                {
                    arguments.Add("/f");
                }
                var result = await ProcessRunner.RunAsync("schtasks.exe", arguments, token, TimeSpan.FromMinutes(1)).ConfigureAwait(false);
                if (result.ExitCode == 0)
                {
                    log.Write(LogEvent.Copied, $"Aufgabe {task.TaskPath}{task.Name}");
                }
                else
                {
                    log.Write(LogEvent.Failed, $"Aufgabe {task.TaskPath}{task.Name}", result.Output.Trim());
                    notes.Add($"Aufgabe {task.Name} nicht angelegt (schtasks {result.ExitCode})");
                }
            }
            finally
            {
                File.Delete(temp);
            }
        }
    }
}
