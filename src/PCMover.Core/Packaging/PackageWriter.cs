using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Core.Packaging;

/// <summary>A file or folder on the source PC and where it belongs on the target PC.</summary>
public sealed record SourceItem(KnownRoot Root, string SourcePath, string TargetPath, FileKind Kind);

/// <summary>Everything the Windows layer collected for one program; <see cref="PackageWriter"/> turns it into a package.</summary>
public sealed class ExportPlan
{
    public required PackageManifest Manifest { get; init; }
    public List<SourceItem> Sources { get; init; } = [];
    public RegistryDump? Registry { get; init; }

    /// <summary>Task XML per task name.</summary>
    public Dictionary<string, string> TaskXml { get; init; } = [];

    /// <summary>Files left out because only the cloud has their content; known after the export.</summary>
    public int OnlyInCloud { get; internal set; }

    /// <summary>For the user, or null if nothing was left out.</summary>
    public string? CloudNote => NoteFor(OnlyInCloud);

    public static string? NoteFor(int onlyInCloud) => onlyInCloud == 0 ? null
        : $"{onlyInCloud} Dateien liegen nur in der Cloud und fehlen im Paket / {onlyInCloud} files are only in the cloud and not in the package";

    public long EstimateBytes() => Sources.Sum(s => SizeOf(s.SourcePath));

    internal static long SizeOf(string path)
    {
        if (File.Exists(path))
        {
            return SourceFiles.IsOnlyInCloud(path) ? 0 : new FileInfo(path).Length;
        }
        if (!Directory.Exists(path))
        {
            return 0;
        }
        try
        {
            return SourceFiles.Below(path).Where(f => !f.OnlyInCloud).Sum(f => SafeLength(f.Path));
        }
        catch (IOException)
        {
            // Only an estimate: the export of this program reports the error, the others go on.
            return 0;
        }
    }

    private static long SafeLength(string file)
    {
        try
        {
            return new FileInfo(file).Length;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }
}

/// <summary>Writes one export package: files with SHA-256, registry, tasks, and the manifest last.</summary>
public static class PackageWriter
{
    public const string FilesFolder = "files";
    public const string RegistryFile = "registry/registry.json";
    public const string TasksFolder = "tasks";
    public const string LogFileName = "export_log.txt";
    private const string CloudOnly = "nur in der Cloud / only in the cloud";

    /// <summary>Folder name for a program: unsafe characters replaced, never empty.</summary>
    public static string SafeFolderName(string programName)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['\\', '/', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var name = new string(programName.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim(' ', '.');
        return name.Length == 0 ? "Programm" : name;
    }

    public static async Task WriteAsync(ExportPlan plan, string packageDirectory, JobContext context, OperationLog log)
    {
        var token = context.CancellationToken;
        var manifest = plan.Manifest;
        manifest.FormatVersion = PackageManifest.CurrentFormatVersion;
        manifest.Complete = false;
        manifest.Files.Clear();
        manifest.RegistryFiles.Clear();
        manifest.MetaFileHashes.Clear();
        Directory.CreateDirectory(packageDirectory);
        ManifestStore.Write(packageDirectory, manifest);

        context.Phase("Dateien zählen");
        var files = new List<(SourceItem Item, string File, string Target)>();
        var onlyInCloudCount = 0;
        plan.OnlyInCloud = 0;
        void Add(SourceItem item, string file, string target, bool onlyInCloud)
        {
            if (!onlyInCloud)
            {
                files.Add((item, file, target));
            }
            else if (log.Write(LogEvent.Skipped, $"{item.Root}\\{target}", CloudOnly))
            {
                onlyInCloudCount++;
            }
        }
        foreach (var item in plan.Sources)
        {
            token.ThrowIfCancellationRequested();
            if (!PathGuard.IsSafeRelative(item.TargetPath, out var reason))
            {
                log.Write(LogEvent.Blocked, item.SourcePath, reason);
                continue;
            }
            if (File.Exists(item.SourcePath))
            {
                Add(item, item.SourcePath, item.TargetPath, SourceFiles.IsOnlyInCloud(item.SourcePath));
            }
            else if (Directory.Exists(item.SourcePath))
            {
                foreach (var (file, onlyInCloud) in SourceFiles.Below(item.SourcePath))
                {
                    var relative = Path.GetRelativePath(item.SourcePath, file).Replace(Path.DirectorySeparatorChar, '\\');
                    var target = item.TargetPath.Length == 0 ? relative : item.TargetPath.TrimEnd('\\', '/') + "\\" + relative;
                    Add(item, file, target, onlyInCloud);
                }
            }
            else
            {
                log.Write(LogEvent.Skipped, item.SourcePath, "nicht vorhanden");
            }
        }
        context.Total(files.Sum(f => SafeLength(f.File)));

        context.Phase("Dateien kopieren");
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (item, file, target) in files)
        {
            token.ThrowIfCancellationRequested();
            if (!seenTargets.Add($"{item.Root}\\{target}"))
            {
                continue;
            }
            var packagePath = $"{FilesFolder}\\{item.Root}\\{target}";
            var destination = PathGuard.Resolve(packageDirectory, packagePath);
            try
            {
                if (SourceFiles.IsOnlyInCloud(file))
                {
                    // OneDrive has released it since the files were counted.
                    log.Write(LogEvent.Skipped, $"{item.Root}\\{target}", CloudOnly);
                    onlyInCloudCount++;
                    continue;
                }
                var size = new FileInfo(file).Length;
                var sha = await FileCopier.CopyAsync(file, destination, context.Done, token).ConfigureAwait(false);
                manifest.Files.Add(new PackageFile
                {
                    PackagePath = packagePath,
                    Root = item.Root,
                    TargetPath = target,
                    Size = size,
                    Sha256 = sha,
                    Kind = item.Kind,
                });
                log.Write(LogEvent.Copied, $"{item.Root}\\{target}", bytes: size);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked or protected file: the export goes on, the log names the file.
                log.Write(LogEvent.Skipped, $"{item.Root}\\{target}", ex.Message);
            }
        }

        context.Phase("Registry und Aufgaben");
        if (plan.Registry is { Keys.Count: > 0 })
        {
            var registryPath = PathGuard.Resolve(packageDirectory, RegistryFile);
            ManifestStore.WriteJsonAtomic(registryPath, plan.Registry);
            manifest.RegistryFiles.Add(RegistryFile);
            manifest.MetaFileHashes[RegistryFile] = await FileCopier.HashAsync(registryPath, null, token).ConfigureAwait(false);
            log.Write(LogEvent.Copied, "Registry", $"{plan.Registry.Keys.Count} Schlüssel");
        }
        var taskIndex = 0;
        foreach (var task in manifest.ScheduledTasks)
        {
            token.ThrowIfCancellationRequested();
            if (!plan.TaskXml.TryGetValue(task.Name, out var xml))
            {
                continue;
            }
            taskIndex++;
            task.XmlFile = $"{TasksFolder}\\task{taskIndex}.xml";
            var xmlPath = PathGuard.Resolve(packageDirectory, task.XmlFile);
            Directory.CreateDirectory(Path.GetDirectoryName(xmlPath)!);
            await File.WriteAllTextAsync(xmlPath, xml, token).ConfigureAwait(false);
            manifest.MetaFileHashes[task.XmlFile] = await FileCopier.HashAsync(xmlPath, null, token).ConfigureAwait(false);
            log.Write(LogEvent.Copied, $"Aufgabe {task.TaskPath}{task.Name}");
        }

        token.ThrowIfCancellationRequested();
        manifest.Complete = true;
        ManifestStore.Write(packageDirectory, manifest);
        plan.OnlyInCloud = onlyInCloudCount;
        if (plan.CloudNote is { } note)
        {
            log.Write(LogEvent.Info, manifest.ProgramName, note);
        }
        log.Write(LogEvent.Info, manifest.ProgramName, $"Export fertig: {manifest.Files.Count} Dateien");
    }

    private static long SafeLength(string file)
    {
        try
        {
            return new FileInfo(file).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
