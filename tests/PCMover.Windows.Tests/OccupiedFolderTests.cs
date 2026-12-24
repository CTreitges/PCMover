using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>
/// PowerShell names no folder in its uninstall entry, so any package could write into it (profile.ps1 runs for every user).
/// The rule is tested in folders of its own, the import with a random folder in AppData\Local that is removed again.
/// </summary>
public sealed class OccupiedFolderTests : IDisposable
{
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("pcmover-occupied-");
    private readonly string _name = "PCMoverTests_" + Guid.NewGuid().ToString("N");

    private string RealFolder => Path.Combine(WindowsRoots.Resolve(KnownRoot.LocalAppData), _name);

    public void Dispose()
    {
        _work.Delete(recursive: true);
        if (Directory.Exists(RealFolder))
        {
            Directory.Delete(RealFolder, recursive: true);
        }
    }

    [Theory]
    // Somebody's program without an entry, the folder itself or one inside it.
    [InlineData(@"PowerShell\7", null, @"PowerShell\7")]
    [InlineData(@"PowerShell\7\Modules\Foo", null, @"PowerShell\7")]
    [InlineData(@"powershell/7", null, @"PowerShell\7")]
    // Nothing there yet, an empty folder, or one that only holds the folders of a vendor.
    [InlineData("Foo", null, null)]
    [InlineData("Empty", null, null)]
    [InlineData(@"Vendor\Foo", null, null)]
    [InlineData("Vendor", null, "Vendor")]
    // "Replace": the program's own folder, known by its place or by its whole name, and nothing else.
    [InlineData(@"PowerShell\7", "PowerShell 7 (x64)", null)]
    [InlineData(@"PowerShell\7", "PowerShell Helper", @"PowerShell\7")]
    [InlineData(@"PowerShell\7\Modules\Git", "Git", @"PowerShell\7")]
    [InlineData(@"Tools\Odd", "Known", null)]
    [InlineData(@"Tools\Odd", "Minecraft Launcher", "Tools")]
    // No program directly in the folder: JetBrains and Java keep theirs in bin.
    [InlineData(@"Java\jdk-21\lib\new", null, @"Java\jdk-21")]
    // Another version Windows lists: a new folder inside it, and "replace" for the first version only.
    [InlineData(@"PostgreSQL\17\lib\new", null, @"PostgreSQL\17")]
    [InlineData(@"PostgreSQL\17", "PostgreSQL 16", @"PostgreSQL\17")]
    [InlineData(@"PostgreSQL\18", "PostgreSQL 16", @"PostgreSQL\18")]
    [InlineData(@"PostgreSQL\16", "PostgreSQL 16", null)]
    [InlineData(@"PostgreSQL\19", "PostgreSQL 16", null)]
    // Its entry names the folder of the installer only.
    [InlineData(@"PowerShell\7", "PowerShell 7.6", null)]
    public void AFolderWithFilesIsFoundUnlessItBelongsToTheReplacedProgram(string target, string? replaced, string? expected)
    {
        File.WriteAllText(Path.Combine(Folder(@"PowerShell\7"), "pwsh.exe"), "");
        File.WriteAllText(Path.Combine(Folder(@"Vendor\Other"), "other.exe"), "");
        File.WriteAllText(Path.Combine(Folder(@"Tools\Odd"), "readme.txt"), "");
        File.WriteAllText(Path.Combine(Folder(@"Java\jdk-21"), "release"), "");
        File.WriteAllText(Path.Combine(Folder(@"PostgreSQL\18"), "readme.txt"), "");
        File.WriteAllText(Path.Combine(Folder("Vendor"), "desktop.ini"), "");
        Folder("Empty");
        ProgramInfo[] installed =
        [
            new() { Name = "PowerShell 7 (x64)" },
            new() { Name = "PowerShell Helper" },
            new() { Name = "PowerShell 7.6", InstallLocation = Path.Combine(_work.FullName, "Package Cache"), InstallFolderProblem = "not a program folder" },
            new() { Name = "PostgreSQL 16", InstallLocation = Folder(@"PostgreSQL\16") },
            new() { Name = "PostgreSQL 17", InstallLocation = Folder(@"PostgreSQL\17") },
            new() { Name = "Git" },
            new() { Name = "Known", InstallLocation = Folder("Tools") },
            new() { Name = "Minecraft Launcher", InstallLocation = Root(KnownRoot.ProgramFiles) },
        ];

        var found = OccupiedFolder.Find(Package("Foo", KnownRoot.ProgramFiles, target), installed.FirstOrDefault(p => p.Name == replaced), installed, Root);

        Assert.Equal(expected is null ? null : Folder(expected), found?.Path, ignoreCase: true);
    }

    [Fact]
    public void TheQuestionNamesAnotherVersionInTheFolder()
    {
        File.WriteAllText(Path.Combine(Folder("Foo"), "foo.exe"), "");
        ProgramInfo[] installed = [new() { Name = "Minecraft Launcher", InstallLocation = Root(KnownRoot.ProgramFiles) }, new() { Name = "Foo 1.2", InstallLocation = Folder("Foo") }];

        Assert.Equal("Foo 1.2", OccupiedFolder.Find(Package("Foo 1.3", KnownRoot.ProgramFiles, "Foo"), null, installed, Root)?.Owner);
    }

    // The user must see where the files go, and must not be calmed by the name of the program that lies beside the target.
    [Theory]
    [InlineData(@"Maker\New", @"Maker\Foo", @"Maker", null)]
    [InlineData(@"Maker\Foo", @"Maker\Foo\bin\64bit", @"Maker", "Foo")]
    [InlineData("Maker", @"Maker\Foo", "Maker", "Foo")]
    public void TheQuestionNamesTheTargetAndNoProgramBesideIt(string target, string own, string occupied, string? owner)
    {
        File.WriteAllText(Path.Combine(Folder("Maker"), "readme.txt"), "");
        ProgramInfo[] installed = [new() { Name = "Foo", InstallLocation = Folder(own) }];

        var found = OccupiedFolder.Find(Package("Foo", KnownRoot.ProgramFiles, target), installed[0], installed, Root)!;

        var folder = Path.Combine(Root(KnownRoot.ProgramFiles), target);
        Assert.Equal((Folder(occupied), owner), (found.Path, found.Owner));
        Assert.Contains($"„{folder}“", found.Description, StringComparison.Ordinal);
        Assert.Equal(owner is not null, found.Description.Contains("„Foo“", StringComparison.Ordinal));
    }

    [Fact]
    public void ThePathFromThePackageDoesNotTurnTheQuestionAround()
    {
        File.WriteAllText(Path.Combine(Folder("Maker"), "readme.txt"), "");

        var found = OccupiedFolder.Find(Package("Foo", KnownRoot.ProgramFiles, "Maker\\New\u202E"), null, [], Root)!;

        Assert.DoesNotContain('\u202E', found.Description);
        Assert.Contains(@"Maker\New?", found.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutProgramFilesNobodyIsAsked()
    {
        File.WriteAllText(Path.Combine(Folder("Foo"), "foo.exe"), "");
        var manifest = Package("Foo", KnownRoot.ProgramFiles, "Foo");
        manifest.Files.Clear();
        Assert.Null(OccupiedFolder.Find(manifest, null, [], Root));
    }

    [Theory]
    [InlineData(null, "old", ConflictChoice.Skip)]
    [InlineData(ConflictChoice.Skip, "old", ConflictChoice.Skip)]
    [InlineData(ConflictChoice.SettingsOnly, "old", ConflictChoice.SettingsOnly)]
    [InlineData(ConflictChoice.Replace, "new", ConflictChoice.Install)]
    public async Task TheImportAsksBeforeItWritesIntoAFolderWithFiles(ConflictChoice? answer, string content, ConflictChoice result)
    {
        Directory.CreateDirectory(RealFolder);
        File.WriteAllText(Path.Combine(RealFolder, "app.exe"), "old");
        var asked = new List<string>();
        var options = new ImportOptions { BackupRoot = Path.Combine(_work.FullName, "backup"), UseWinget = false };
        if (answer is { } choice)
        {
            options = new ImportOptions
            {
                BackupRoot = options.BackupRoot,
                UseWinget = false,
                ResolveOccupiedFolder = (_, occupied) =>
                {
                    asked.Add(occupied.Path);
                    return Task.FromResult(choice);
                },
            };
        }

        var outcome = await Import(options);

        Assert.Equal(content, File.ReadAllText(Path.Combine(RealFolder, "app.exe")));
        Assert.Equal(result, outcome.Choice);
        Assert.Equal(answer is null ? [] : [RealFolder], asked);
        var start = result switch
        {
            ConflictChoice.Skip => "Programm und Einstellungen übersprungen",
            ConflictChoice.SettingsOnly => "Programmdateien nicht übertragen",
            _ => "In einen vorhandenen Ordner geschrieben",
        };
        Assert.Contains(outcome.Notes, n => n.StartsWith(start, StringComparison.Ordinal) && n.Contains(RealFolder, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewFolderAndTheOwnFolderAreWrittenWithoutAQuestion(bool update)
    {
        if (update)
        {
            Directory.CreateDirectory(RealFolder);
            File.WriteAllText(Path.Combine(RealFolder, "app.exe"), "old");
        }
        var options = new ImportOptions
        {
            BackupRoot = Path.Combine(_work.FullName, "backup"),
            UseWinget = false,
            InstalledPrograms = update ? [new ProgramInfo { Name = "PCMover Occupied Test", InstallLocation = RealFolder }] : [],
            ResolveConflict = _ => Task.FromResult(ConflictChoice.Replace),
            ResolveOccupiedFolder = (_, occupied) => throw new InvalidOperationException($"asked for {occupied.Path}"),
        };

        await Import(options);

        Assert.Equal("new", File.ReadAllText(Path.Combine(RealFolder, "app.exe")));
    }

    // The window looks up the result of a package by the name of its job.
    [Fact]
    public async Task TwoPackagesOfOneNameKeepTheirOwnResult()
    {
        var folders = new List<string>();
        using var log = new OperationLog(null);
        foreach (var publisher in new[] { "first", "second" })
        {
            var folder = Path.Combine(_work.FullName, publisher);
            var plan = new ExportPlan { Manifest = new PackageManifest { ProgramName = "Foo", Publisher = publisher, WingetId = "PCMover.Test" }, Registry = new RegistryDump() };
            await Run([new JobItem<string>("x", 1, folder)], (path, ctx) => PackageWriter.WriteAsync(plan, path, ctx, log));
            folders.Add(folder);
        }
        var options = new ImportOptions
        {
            BackupRoot = Path.Combine(_work.FullName, "backup"),
            UseWinget = false,
            InstalledPrograms = [new ProgramInfo { Name = "Foo" }],
            ResolveConflict = m => Task.FromResult(m.Publisher == "first" ? ConflictChoice.Skip : ConflictChoice.Replace),
        };
        var outcomes = new System.Collections.Concurrent.ConcurrentBag<ImportOutcome>();

        var results = await Run(JobNames.MakeUnique([.. folders.Select(f => new JobItem<string>("Foo", 1, f))]),
            async (path, ctx) => outcomes.Add(await WindowsImporter.ImportAsync(path, options, ctx, log)));

        Assert.Equal([ConflictChoice.Skip, ConflictChoice.Replace], results.Select(r => outcomes.First(o => o.Program == r.Name).Choice));
    }

    private async Task<ImportOutcome> Import(ImportOptions options)
    {
        var source = Directory.CreateDirectory(Path.Combine(_work.FullName, "source")).FullName;
        File.WriteAllText(Path.Combine(source, "app.exe"), "new");
        var package = Path.Combine(_work.FullName, "pkg");
        var plan = new ExportPlan
        {
            Manifest = new PackageManifest { ProgramName = "PCMover Occupied Test", InstallLocation = source, InstallRoot = KnownRoot.LocalAppData, InstallRelativePath = _name },
            Sources = [new SourceItem(KnownRoot.LocalAppData, source, _name, FileKind.Program)],
            Registry = new RegistryDump(),
        };
        ImportOutcome? outcome = null;
        using var log = new OperationLog(null);
        await Run([new JobItem<string>("Test", 1, package)], async (path, ctx) =>
        {
            await PackageWriter.WriteAsync(plan, path, ctx, log);
            outcome = await WindowsImporter.ImportAsync(path, options, ctx, log);
        });
        return outcome!;
    }

    private static async Task<IReadOnlyList<JobResult>> Run(IReadOnlyList<JobItem<string>> items, Func<string, JobContext, Task> work)
    {
        var results = await new JobQueue<string>(2).RunAsync(items, work, null, CancellationToken.None);
        Assert.All(results, r => Assert.True(r.Error is null, r.Error));
        return results;
    }

    private static PackageManifest Package(string name, KnownRoot root, string folder) => new()
    {
        ProgramName = name,
        InstallRoot = root,
        InstallRelativePath = folder,
        Files = [new PackageFile { Root = root, TargetPath = folder + @"\app.exe", Kind = FileKind.Program }],
    };

    private string Root(KnownRoot root) => Path.Combine(_work.FullName, root.ToString());

    private string Folder(string relative) => Directory.CreateDirectory(Path.Combine(Root(KnownRoot.ProgramFiles), relative)).FullName;
}
