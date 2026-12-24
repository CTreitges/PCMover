using Microsoft.Win32;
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

    /// <summary>Asked before program files go into a folder that is there already and may belong to another program. Any answer but skip and "settings only" writes into it.</summary>
    public Func<PackageManifest, OccupiedFolder, Task<ConflictChoice>> ResolveOccupiedFolder { get; init; } = (_, _) => Task.FromResult(ConflictChoice.Skip);

    public bool UseWinget { get; init; } = true;

    /// <summary>If winget fails: copy the program folder from the package instead.</summary>
    public bool FallbackToCopy { get; init; } = true;

    /// <summary>Services and tasks that run programs outside the install folder (threat T4).</summary>
    public bool AllowExternalCommands { get; init; }

    public string BackupRoot { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PCMover_Backups");

    /// <summary>Installed programs on this PC; scanned once per import run.</summary>
    public IReadOnlyList<ProgramInfo> InstalledPrograms { get; init; } = [];
}

/// <param name="Program">Name of the job, which is unique in a run (<see cref="JobNames"/>), not always the name in the package.</param>
public sealed record ImportOutcome(
    string Program,
    ConflictChoice Choice,
    bool InstalledByWinget,
    int FilesRestored,
    int FilesBackedUp,
    int RegistryKeys,
    IReadOnlyList<string> BlockedRegistryKeys,
    IReadOnlyList<string> Notes,
    string BackupDirectory)
{
    // Both quote the package; each entry is one line of the report.
    public IReadOnlyList<string> BlockedRegistryKeys { get; } = [.. BlockedRegistryKeys.Select(ReportText.OneLine)];

    public IReadOnlyList<string> Notes { get; } = [.. Notes.Select(ReportText.OneLine)];
}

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
            return new ImportOutcome(context.Name, choice, false, 0, 0, 0, [], ["schon installiert, übersprungen"], "");
        }

        context.Phase("Paket prüfen");
        var report = await PackageVerifier.VerifyAsync(packageDirectory, manifest, WindowsRoots.Resolve, context.Done, token).ConfigureAwait(false);
        if (!report.Ok)
        {
            foreach (var error in report.Errors)
            {
                log.Write(LogEvent.Blocked, error);
            }
            throw new UnsafePackageException($"Paket abgelehnt: {report.Errors[0]}{(report.Errors.Count > 1 ? $" (+{report.Errors.Count - 1} weitere)" : "")}");
        }

        // Two packages of one name may run at the same time; the second must not replace the backup of the first.
        var backupDirectory = Path.Combine(options.BackupRoot, $"{PackageWriter.SafeFolderName(context.Name)}_{DateTime.Now:yyyyMMdd_HHmmss}");
        var notes = new List<string>();
        notes.AddRange(report.BlockedFiles.Select(f => $"gesperrt: {f}"));

        var dumps = report.RegistryDumps;
        var isAdmin = IsAdministrator();
        if (NeedsAdmin(manifest, choice, dumps) && !isAdmin)
        {
            throw new UnauthorizedAccessException("Für diesen Import sind Administratorrechte nötig (Programme-Ordner, Dienste, Aufgaben oder System-PATH). Bitte PCMover als Administrator starten.");
        }

        if (FileRestorer.IncludesProgramFiles(choice) && ForeignOwner(manifest, options.InstalledPrograms) is { } owner)
        {
            throw new UnsafePackageException($"Der Installationsordner gehört schon zu „{owner}“; der Import würde dessen Dateien ersetzen.");
        }

        // Looked up before winget runs, whose installer fills the folder itself.
        var occupied = FileRestorer.IncludesProgramFiles(choice) ? OccupiedFolder.Find(manifest, installed, options.InstalledPrograms, WindowsRoots.Resolve) : null;

        var installedByWinget = false;
        string? wingetProblem = null;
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
                wingetProblem = message;
            }
        }

        if (!installedByWinget && occupied is not null)
        {
            var answer = await options.ResolveOccupiedFolder(manifest, occupied).ConfigureAwait(false);
            // The question may have waited behind others; the program may be canceled by now.
            token.ThrowIfCancellationRequested();
            if (answer is ConflictChoice.Skip or ConflictChoice.SettingsOnly)
            {
                choice = answer;
                log.Write(LogEvent.Skipped, $"{manifest.ProgramName} Programmordner", occupied.Description);
                notes.Add($"{(choice == ConflictChoice.Skip ? "Programm und Einstellungen übersprungen" : "Programmdateien nicht übertragen")}: {occupied.Description}");
            }
            else
            {
                notes.Add($"In einen vorhandenen Ordner geschrieben: {occupied.Description}");
            }
        }
        if (wingetProblem is not null)
        {
            notes.Add(FileRestorer.IncludesProgramFiles(choice) ? $"{wingetProblem} — Programmordner wird stattdessen kopiert" : wingetProblem);
        }
        if (choice == ConflictChoice.Skip)
        {
            return new ImportOutcome(context.Name, choice, false, 0, 0, 0, [], notes, "");
        }

        if (!installedByWinget && FileRestorer.IncludesProgramFiles(choice) && manifest.WingetId is not null && manifest.InstallRoot is null)
        {
            // Without winget: the export leaves out a folder the import refuses, so only the settings are in the package.
            notes.Add("Programmdateien nicht übertragen: Sie stecken nicht im Paket, nur winget kann das Programm installieren. Bitte winget einschalten oder das Programm selbst installieren");
        }

        context.Phase("Dateien kopieren");
        var (restored, backedUp) = await FileRestorer.RestoreAsync(packageDirectory, manifest, WindowsRoots.Resolve, choice,
            Path.Combine(backupDirectory, "files"), context, log, installedByWinget).ConfigureAwait(false);

        context.Phase("Registry");
        var registryBackup = new RegistryDump();
        var written = 0;
        var blocked = new List<string>();
        try
        {
            var settingsOnly = installedByWinget || choice == ConflictChoice.SettingsOnly;
            foreach (var dump in dumps)
            {
                var (count, blockedKeys) = RegistryIo.Import(dump, manifest.ProgramName, report.ProgramRegistryRoots, key => IncludeKey(key, settingsOnly), isAdmin, registryBackup);
                written += count;
                blocked.AddRange(blockedKeys);
            }
        }
        finally
        {
            // Write the old values even if a key fails midway, so nothing overwritten is lost (threat T5).
            if (registryBackup.Keys.Count > 0)
            {
                ManifestStore.WriteJsonAtomic(Path.Combine(backupDirectory, "registry_backup.json"), registryBackup);
            }
        }
        foreach (var key in blocked)
        {
            log.Write(LogEvent.Blocked, key, "gesperrter Registry-Schlüssel");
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
                    var external = report.ExternalCommands.ToHashSet();
                    await CreateServicesAsync(manifest, installDirectory, external, options, log, notes, RunServiceControl, token).ConfigureAwait(false);
                    await RegisterTasksAsync(report.TaskXml, report.ProgramFiles, manifest, installDirectory, external, choice, options, log, notes, TaskRegistrar.RegisterAsync, token).ConfigureAwait(false);
                }
            }
        }

        return new ImportOutcome(context.Name, choice, installedByWinget, restored, backedUp, written, blocked, notes,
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

    /// <summary>
    /// Another installed program whose folder is the target install folder, lies in it or contains it. Another version of
    /// the same program ("Foo 1.2" for "Foo 1.3") is no other one: <see cref="OccupiedFolder"/> asks about its folder.
    /// </summary>
    internal static string? ForeignOwner(PackageManifest manifest, IEnumerable<ProgramInfo> installed)
    {
        if (manifest.InstallRoot is null || manifest.InstallRelativePath is null)
        {
            return null;
        }
        var target = PathGuard.Resolve(WindowsRoots.Resolve(manifest.InstallRoot.Value), manifest.InstallRelativePath);
        foreach (var program in installed)
        {
            if (program.InstallLocation is null || OccupiedFolder.IsAroundARoot(program.InstallLocation, WindowsRoots.Resolve)
                || PackageRules.IsSameProgram(manifest.ProgramName, program.Name)
                || (manifest.WingetId is not null && string.Equals(program.WingetId, manifest.WingetId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            if (PathGuard.RelativeIfBelow(program.InstallLocation, target) is not null || PathGuard.RelativeIfBelow(target, program.InstallLocation) is not null)
            {
                return program.Name;
            }
        }
        return null;
    }

    // PATH is read, extended and written back; parallel imports must not lose each other's entries.
    private static readonly Lock PathLock = new();

    /// <summary>Admin is needed for machine folders, machine registry, services, tasks and the system PATH.</summary>
    internal static bool NeedsAdmin(PackageManifest manifest, ConflictChoice choice, IEnumerable<RegistryDump> dumps) =>
        AdminNeeds.Parts(manifest, choice, WindowsRoots.Resolve, dumps.SelectMany(d => d.Keys).Select(k => k.Path)).Count > 0;

    internal static void AddPathEntries(PackageManifest manifest, string installDirectory, string backupDirectory, bool isAdmin, OperationLog log, List<string> notes)
    {
        lock (PathLock)
        {
            AddPathEntries(manifest, installDirectory, backupDirectory, isAdmin, log, notes, PathVariable.Read, PathVariable.Write);
        }
    }

    /// <param name="read">Reads the PATH; tests give one of their own, like the next one, instead of changing the real one.</param>
    internal static void AddPathEntries(PackageManifest manifest, string installDirectory, string backupDirectory, bool isAdmin, OperationLog log, List<string> notes,
        Func<EnvironmentVariableTarget, (string? Raw, RegistryValueKind Kind)> read, Action<EnvironmentVariableTarget, string, RegistryValueKind> write)
    {
        // By the PATH that is meant, not by the text in the package: that names no file and splits no backup.
        foreach (var group in manifest.PathEntries.GroupBy(p => p.Scope == "Machine" ? EnvironmentVariableTarget.Machine : EnvironmentVariableTarget.User))
        {
            var target = group.Key;
            if (target == EnvironmentVariableTarget.Machine && !isAdmin)
            {
                notes.Add("System-PATH nicht geändert: keine Administratorrechte");
                continue;
            }
            if (target == EnvironmentVariableTarget.Machine && manifest.InstallRoot is KnownRoot.LocalAppData or KnownRoot.RoamingAppData)
            {
                // A user-writable folder in the system PATH would let any user plant programs for all users.
                notes.Add("System-PATH nicht geändert: Programmordner liegt im Benutzerprofil");
                continue;
            }
            // Raw registry text, not Environment.Get/SetEnvironmentVariable: that API expands %VAR% entries on read and
            // writes REG_SZ, which would freeze the target's whole PATH (review t3-1).
            var (current, kind) = read(target);
            if (current is null)
            {
                notes.Add($"PATH {target} nicht geändert: der Wert hat den Typ {kind} statt Text");
                continue;
            }
            var folders = group.Select(entry => PathGuard.Resolve(installDirectory, entry.RelativeToInstall)).ToList();
            // Windows expands %VAR% only in a REG_EXPAND_SZ PATH; in a REG_SZ PATH the text is meant literally.
            Func<string, string> expand = kind == RegistryValueKind.ExpandString ? Environment.ExpandEnvironmentVariables : entry => entry;
            var (extended, added) = PathList.Append(current, folders, expand);
            if (added == 0)
            {
                continue;
            }
            Directory.CreateDirectory(backupDirectory);
            File.WriteAllText(Path.Combine(backupDirectory, $"PATH_{target}_vorher.txt"), current, new UTF8Encoding(false));
            // Only appends: the text that was there before stays byte-identical in front, value kind kept.
            write(target, extended, kind);
            log.Write(LogEvent.Copied, $"PATH {target}", $"{added} Einträge ergänzt");
            if (target == EnvironmentVariableTarget.Machine && folders.Any(folder => ProgramPlaces.Of(folder) != ProgramPlaces.Place.Protected))
            {
                notes.Add($"System-PATH ergänzt um einen Ordner außerhalb von „Programme“, in dem meist jeder Benutzer Dateien ändern kann: {installDirectory}");
            }
        }
    }

    /// <summary>Account to create a service with; null = the service is not created. The note goes to the report.</summary>
    internal static (string? Account, string? Note) AccountFor(ServiceEntry service)
    {
        // Before the account: such a service may name LocalSystem or nothing, and older packages carry the type as well.
        if (ServiceScanner.IsUserService(service.ServiceType))
        {
            return (null, $"Dienst {service.Name} nicht angelegt: Er läuft als angemeldeter Benutzer, das überträgt PCMover nicht. Bitte das Programm neu installieren");
        }
        if (service.Account is null)
        {
            return (ServiceAccounts.LocalSystem, $"Dienst {service.Name}: Das Paket nennt kein Konto (ältere PCMover-Version), er läuft als LocalSystem");
        }
        var account = ServiceAccounts.Transferable(service.Account, service.Name);
        return (account, account is null
            ? $"Dienst {service.Name} nicht angelegt: Er lief unter dem Konto „{ReportText.Printable(service.Account)}“, das überträgt PCMover nicht. Bitte das Programm neu installieren oder den Dienst von Hand einrichten"
            : null);
    }

    internal static string[] CreateArguments(ServiceEntry service, string binPath, string account) =>
        ["create", service.Name, "binPath=", binPath, "start=", service.StartMode, "DisplayName=", service.DisplayName ?? service.Name, "obj=", account];

    private static Task<ProcessResult> RunServiceControl(string[] arguments, CancellationToken token) =>
        ProcessRunner.RunAsync(SystemTools.ServiceControl, arguments, token, TimeSpan.FromMinutes(1));

    // In a line of the report the name from the package stands behind the reason, so it cannot hide it.
    private const string FromOpenFolder = "unter einem Systemkonto aus einem Ordner außerhalb von „Programme“, in dem meist jeder Benutzer Dateien ändern kann";

    /// <param name="serviceControl">Runs sc.exe; tests look at the calls instead of creating services.</param>
    internal static async Task CreateServicesAsync(PackageManifest manifest, string installDirectory, HashSet<string> external, ImportOptions options, OperationLog log, List<string> notes,
        Func<string[], CancellationToken, Task<ProcessResult>> serviceControl, CancellationToken token)
    {
        var existing = ServiceScanner.ReadAll().Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var service in manifest.Services)
        {
            // The package check decided this from the package's program files, not from the manifest fields (T4).
            if (external.Contains(PackageVerifier.Report.ServiceLabel(service)) && !options.AllowExternalCommands)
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
            var (account, accountNote) = AccountFor(service);
            if (account is null)
            {
                notes.Add(accountNote!);
                log.Write(LogEvent.Blocked, $"Dienst {service.Name}", "Konto nicht übertragbar");
                continue;
            }
            var exe = PathGuard.Resolve(installDirectory, service.ExecutableRelativeToInstall);
            var place = ProgramPlaces.Of(exe);
            if (ProgramPlaces.Refusal(place) is { } refusal)
            {
                log.Write(LogEvent.Blocked, $"Dienst {service.Name}", refusal);
                notes.Add($"Dienst nicht angelegt, {refusal}: {service.Name}");
                continue;
            }
            var binPath = $"\"{exe}\"{(string.IsNullOrWhiteSpace(service.Arguments) ? "" : " " + service.Arguments)}";
            var create = await serviceControl(CreateArguments(service, binPath, account), token).ConfigureAwait(false);
            if (create.ExitCode != 0)
            {
                log.Write(LogEvent.Failed, $"Dienst {service.Name}", create.Output.Trim());
                notes.Add($"Dienst {service.Name} nicht angelegt (sc {create.ExitCode})");
                continue;
            }
            log.Write(LogEvent.Copied, $"Dienst {service.Name}", $"Start {service.StartMode}, Konto {account}");
            if (accountNote is not null)
            {
                notes.Add(accountNote);
            }
            if (place == ProgramPlaces.Place.Open)
            {
                notes.Add($"Dienst läuft {FromOpenFolder}: {service.Name}");
            }
            if (service.StartMode == "auto")
            {
                var start = await serviceControl(["start", service.Name], token).ConfigureAwait(false);
                if (start.ExitCode != 0)
                {
                    notes.Add($"Dienst {service.Name} angelegt, Start fehlgeschlagen (sc {start.ExitCode}); nach Neustart erneut prüfen");
                }
            }
        }
    }

    /// <param name="register">Path, XML, replace: registers a task; tests look at the calls instead of creating tasks.</param>
    internal static async Task RegisterTasksAsync(IReadOnlyDictionary<string, string> verifiedXml, HashSet<string> verifiedProgramFiles, PackageManifest manifest, string installDirectory, HashSet<string> external, ConflictChoice choice, ImportOptions options, OperationLog log, List<string> notes,
        Func<string, string, bool, CancellationToken, Task<string?>> register, CancellationToken token)
    {
        foreach (var task in manifest.ScheduledTasks.Where(t => t.XmlFile.Length > 0))
        {
            // Decided by the package check from the commands in the task XML itself (T4).
            if (external.Contains(PackageVerifier.Report.TaskLabel(task)) && !options.AllowExternalCommands)
            {
                log.Write(LogEvent.Blocked, PackageVerifier.Report.TaskLabel(task), "Befehl außerhalb des Programmordners");
                notes.Add($"Aufgabe {task.Name} nicht angelegt: Befehl außerhalb des Programmordners");
                continue;
            }
            // The XML checked by the package check (read once), with its commands pointed at the imported program
            // folder: the registered text is the checked text (review round 2).
            if (!verifiedXml.TryGetValue(PackageVerifier.Report.TaskLabel(task), out var checkedXml))
            {
                continue;
            }
            var rights = new List<string>();
            var xml = PackageRules.PrepareTaskXml(checkedXml, manifest.InstallLocation, installDirectory, verifiedProgramFiles, rights)
                ?? TaskRights.Prepare(checkedXml, rights);
            // Empty for a task that runs as a user: it gets no rights the owner of the folder does not have.
            var places = xml is null ? [] : TaskRights.SystemCommands(xml).Select(ProgramPlaces.Of).ToList();
            if (places.Select(ProgramPlaces.Refusal).FirstOrDefault(r => r is not null) is { } refusal)
            {
                log.Write(LogEvent.Blocked, PackageVerifier.Report.TaskLabel(task), refusal);
                notes.Add($"Aufgabe nicht angelegt, {refusal}: {task.Name}");
                continue;
            }
            var problem = xml is null
                ? "Die Beschreibung der Aufgabe ist nicht lesbar"
                : await register(task.TaskPath.TrimEnd('\\') + "\\" + task.Name, xml, choice == ConflictChoice.Replace, token).ConfigureAwait(false);
            if (problem is null)
            {
                var runs = rights.Count > 0 ? "läuft " + string.Join(", ", rights) : null;
                log.Write(LogEvent.Copied, $"Aufgabe {task.TaskPath}{task.Name}", runs);
                if (runs is not null)
                {
                    // The name comes from the package as well, so it stands behind the rights.
                    notes.Add($"Aufgabe {runs}: {task.Name}");
                }
                if (places.Contains(ProgramPlaces.Place.Open))
                {
                    notes.Add($"Aufgabe läuft {FromOpenFolder}: {task.Name}");
                }
            }
            else
            {
                log.Write(LogEvent.Failed, $"Aufgabe {task.TaskPath}{task.Name}", problem);
                notes.Add($"Aufgabe {task.Name} nicht angelegt: {problem}");
            }
        }
    }
}
