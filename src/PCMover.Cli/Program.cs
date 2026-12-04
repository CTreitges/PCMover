using System.Globalization;
using System.Text;
using System.Text.Json;
using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Progress;
using PCMover.Windows;

namespace PCMover.Cli;

/// <summary>
/// Command line of PCMover: list, export, import, check. Used by the CI tests and for scripts.
/// Exit code 0 = all fine, 1 = at least one program failed, 2 = wrong call.
/// </summary>
internal static class Program
{
    private const string Usage = """
        PCMover v3 – Kommandozeile
          pcmover-cli list [--json]
          pcmover-cli export --out <ordner> [--parallel <n>] [--stats <datei>] <programm> [<programm> ...]
          pcmover-cli import --from <ordner> [--conflict skip|settings|replace] [--no-winget] [--no-fallback]
                             [--allow-external-commands] [--backup <ordner>] [--parallel <n>] [--stats <datei>] [<programm> ...]
          pcmover-cli check --from <ordner>
        """;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length == 0)
        {
            Console.WriteLine(Usage);
            return 2;
        }
        try
        {
            var options = Options.Parse(args.Skip(1));
            return args[0] switch
            {
                "list" => await ListAsync(options),
                "export" => await ExportAsync(options),
                "import" => await ImportAsync(options),
                "check" => await CheckAsync(options),
                _ => Fail($"Unbekannter Befehl {args[0]}"),
            };
        }
        catch (ArgumentException ex)
        {
            return Fail(ex.Message);
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        Console.Error.WriteLine(Usage);
        return 2;
    }

    private static async Task<int> ListAsync(Options options)
    {
        var programs = await ProgramScanner.ScanAsync(CancellationToken.None);
        if (options.Flags.Contains("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(programs, ManifestStore.JsonOptions));
            return 0;
        }
        foreach (var p in programs)
        {
            var light = p.Rating switch { Portability.Green => "GRÜN", Portability.Yellow => "GELB", _ => "ROT " };
            Console.WriteLine($"{light}  {p.Name}  [{p.WingetId ?? "kein winget"}]  {p.InstallLocation}");
            foreach (var reason in p.RatingReasons)
            {
                Console.WriteLine($"        {reason}");
            }
        }
        Console.WriteLine($"AMPEL-SUMME: grün {programs.Count(p => p.Rating == Portability.Green)}, gelb {programs.Count(p => p.Rating == Portability.Yellow)}, rot {programs.Count(p => p.Rating == Portability.Red)}");
        return 0;
    }

    private static async Task<int> ExportAsync(Options options)
    {
        var outDir = options.Required("out");
        if (options.Names.Count == 0)
        {
            throw new ArgumentException("Mindestens ein Programmname nötig");
        }
        var programs = await ProgramScanner.ScanAsync(CancellationToken.None);
        var exporter = new WindowsExporter();
        var items = new List<JobItem<(ExportPlan Plan, string Folder)>>();
        var failedEarly = 0;
        foreach (var name in options.Names)
        {
            var program = programs.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (program is null)
            {
                Console.WriteLine($"FEHLER {name}: nicht installiert");
                failedEarly++;
                continue;
            }
            try
            {
                var plan = exporter.BuildPlan(program);
                var folder = Path.Combine(outDir, PackageWriter.SafeFolderName(program.Name));
                items.Add(new JobItem<(ExportPlan, string)>(program.Name, plan.EstimateBytes(), (plan, folder)));
            }
            catch (InvalidOperationException ex)
            {
                Console.WriteLine($"ABGELEHNT {name}: {ex.Message}");
                failedEarly++;
            }
        }
        var queue = new JobQueue<(ExportPlan Plan, string Folder)>(options.Parallel);
        var printer = new ProgressPrinter();
        var started = DateTime.UtcNow;
        var results = await queue.RunAsync(items, async (item, ctx) =>
        {
            using var log = new OperationLog(Path.Combine(item.Folder, PackageWriter.LogFileName));
            await PackageWriter.WriteAsync(item.Plan, item.Folder, ctx, log);
        }, printer, CancellationToken.None);
        var seconds = (DateTime.UtcNow - started).TotalSeconds;
        printer.Flush(queue.Tracker.Snapshot());
        return Finish(results, queue.MaxConcurrency, seconds, printer, options, failedEarly, null);
    }

    private static async Task<int> ImportAsync(Options options)
    {
        var from = options.Required("from");
        var packages = FindPackages(from).Where(p => options.Names.Count == 0 || options.Names.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        if (packages.Count == 0)
        {
            Console.WriteLine($"FEHLER: keine Pakete in {from}");
            return 1;
        }
        var conflict = options.Value("conflict") switch
        {
            null or "skip" => ConflictChoice.Skip,
            "settings" => ConflictChoice.SettingsOnly,
            "replace" => ConflictChoice.Replace,
            var other => throw new ArgumentException($"--conflict {other} unbekannt"),
        };
        var installed = await ProgramScanner.ScanAsync(CancellationToken.None);
        var importOptions = new ImportOptions
        {
            ResolveConflict = _ => Task.FromResult(conflict),
            UseWinget = !options.Flags.Contains("no-winget"),
            FallbackToCopy = !options.Flags.Contains("no-fallback"),
            AllowExternalCommands = options.Flags.Contains("allow-external-commands"),
            BackupRoot = options.Value("backup") ?? new ImportOptions().BackupRoot,
            InstalledPrograms = installed,
        };
        // winget installs one package at a time; more parallelism only helps the file copies.
        var queue = new JobQueue<string>(options.Parallel);
        var printer = new ProgressPrinter();
        var outcomes = new List<ImportOutcome>();
        var started = DateTime.UtcNow;
        var items = packages.Select(p => new JobItem<string>(p.Name, PackageSize(p.Folder), p.Folder)).ToList();
        var results = await queue.RunAsync(items, async (folder, ctx) =>
        {
            using var log = new OperationLog(Path.Combine(importOptions.BackupRoot, "logs", $"{PackageWriter.SafeFolderName(ctx.Name)}_import_log.txt"));
            var outcome = await WindowsImporter.ImportAsync(folder, importOptions, ctx, log);
            lock (outcomes)
            {
                outcomes.Add(outcome);
            }
        }, printer, CancellationToken.None);
        var seconds = (DateTime.UtcNow - started).TotalSeconds;
        printer.Flush(queue.Tracker.Snapshot());
        foreach (var o in outcomes.OrderBy(o => o.Program))
        {
            Console.WriteLine($"IMPORT {o.Program}: {o.Choice}, winget {(o.InstalledByWinget ? "ja" : "nein")}, Dateien {o.FilesRestored} (Sicherung {o.FilesBackedUp}), Registry {o.RegistryKeys}, gesperrt {o.BlockedRegistryKeys.Count}{(o.BackupDirectory.Length > 0 ? $", Sicherung in {o.BackupDirectory}" : "")}");
            foreach (var key in o.BlockedRegistryKeys)
            {
                Console.WriteLine($"  GESPERRT {key}");
            }
            foreach (var note in o.Notes)
            {
                Console.WriteLine($"  HINWEIS {note}");
            }
        }
        return Finish(results, queue.MaxConcurrency, seconds, printer, options, 0, outcomes);
    }

    private static async Task<int> CheckAsync(Options options)
    {
        var failed = 0;
        foreach (var package in FindPackages(options.Required("from")))
        {
            try
            {
                var manifest = ManifestStore.Load(package.Folder);
                var report = await PackageVerifier.VerifyAsync(package.Folder, manifest, null, CancellationToken.None);
                Console.WriteLine(report.Ok
                    ? $"OK {manifest.ProgramName}: {manifest.Files.Count} Dateien, Ampel {manifest.Rating}, gesperrte Schlüssel {report.BlockedRegistryKeys.Count}, fremde Befehle {report.ExternalCommands.Count}"
                    : $"ABGELEHNT {manifest.ProgramName}: {string.Join("; ", report.Errors)}");
                failed += report.Ok ? 0 : 1;
            }
            catch (Exception ex) when (ex is InvalidDataException or LegacyPackageException or IncompletePackageException or JsonException)
            {
                Console.WriteLine($"ABGELEHNT {package.Name}: {ex.Message}");
                failed++;
            }
        }
        return failed == 0 ? 0 : 1;
    }

    private static int Finish(IReadOnlyList<JobResult> results, int maxConcurrency, double seconds, ProgressPrinter printer, Options options, int failedEarly, List<ImportOutcome>? outcomes)
    {
        foreach (var r in results)
        {
            Console.WriteLine($"{(r.State == JobState.Completed ? "FERTIG" : r.State.ToString().ToUpperInvariant())} {r.Name} ({r.Duration.TotalSeconds:F1} s){(r.Error is null ? "" : $": {r.Error}")}");
        }
        Console.WriteLine($"ERGEBNIS: {results.Count(r => r.State == JobState.Completed)}/{results.Count + failedEarly} fertig, max gleichzeitig {maxConcurrency}, {seconds:F1} s, Fortschritt monoton {(printer.Monotonic ? "ja" : "nein")}, Ende {printer.Last:F0}");
        var statsPath = options.Value("stats");
        if (statsPath is not null)
        {
            var stats = new
            {
                maxConcurrency,
                seconds,
                monotonic = printer.Monotonic,
                finalPercent = printer.Last,
                updates = printer.Updates,
                jobs = results.Select(r => new { r.Name, State = r.State.ToString(), r.Error, seconds = r.Duration.TotalSeconds }),
                outcomes,
            };
            File.WriteAllText(statsPath, JsonSerializer.Serialize(stats, ManifestStore.JsonOptions));
        }
        return failedEarly == 0 && results.All(r => r.State == JobState.Completed) ? 0 : 1;
    }

    private static List<(string Name, string Folder)> FindPackages(string from)
    {
        if (File.Exists(Path.Combine(from, ManifestStore.ManifestFileName)))
        {
            return [(Path.GetFileName(Path.TrimEndingDirectorySeparator(from)), from)];
        }
        return Directory.Exists(from)
            ? [.. Directory.EnumerateDirectories(from)
                .Where(d => File.Exists(Path.Combine(d, ManifestStore.ManifestFileName)))
                .Select(d => (ReadName(d), d))]
            : [];
    }

    private static string ReadName(string folder)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, ManifestStore.ManifestFileName)));
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (property.Name.Equals("programName", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                {
                    return property.Value.GetString()!;
                }
            }
        }
        catch (JsonException)
        {
            // Broken manifest: the import reports it.
        }
        return Path.GetFileName(folder);
    }

    private static long PackageSize(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

    /// <summary>Prints a progress line when the overall value or a job state changes; checks that it never goes back.</summary>
    private sealed class ProgressPrinter : IProgress<QueueProgress>
    {
        private readonly Lock _lock = new();
        private string _lastLine = "";

        public bool Monotonic { get; private set; } = true;
        public double Last { get; private set; }
        public int Updates { get; private set; }

        public void Report(QueueProgress value)
        {
            lock (_lock)
            {
                if (value.Percent < Last)
                {
                    Monotonic = false;
                }
                Last = value.Percent;
                Updates++;
                var jobs = string.Join(" | ", value.Jobs.Select(j => $"{j.Name} {j.Percent:F0}% {j.Phase}"));
                var line = $"FORTSCHRITT {value.Percent:F0}% laufend {value.Running} fertig {value.Finished}/{value.Total}{(value.Remaining is { } r ? $" rest {r:mm\\:ss}" : "")} | {jobs}";
                if (line != _lastLine)
                {
                    Console.WriteLine(line);
                    _lastLine = line;
                }
            }
        }

        public void Flush(QueueProgress final) => Report(final);
    }

    private sealed class Options
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Names { get; } = [];

        public int Parallel => int.TryParse(Value("parallel"), out var n) ? n : JobQueue<int>.DefaultParallelism;

        public string? Value(string name) => Values.TryGetValue(name, out var v) ? v : null;

        public string Required(string name) => Value(name) ?? throw new ArgumentException($"--{name} fehlt");

        private static readonly HashSet<string> WithValue = ["out", "from", "parallel", "stats", "conflict", "backup"];

        public static Options Parse(IEnumerable<string> args)
        {
            var options = new Options();
            using var e = args.GetEnumerator();
            while (e.MoveNext())
            {
                var arg = e.Current;
                if (arg.StartsWith("--", StringComparison.Ordinal))
                {
                    var name = arg[2..];
                    if (WithValue.Contains(name))
                    {
                        options.Values[name] = e.MoveNext() ? e.Current : throw new ArgumentException($"--{name} braucht einen Wert");
                    }
                    else
                    {
                        options.Flags.Add(name);
                    }
                }
                else
                {
                    options.Names.Add(arg);
                }
            }
            return options;
        }
    }
}
