using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Safety;

namespace PCMover.Core.Tests;

/// <summary>
/// Security audit 2026-12-09, finding P-9: the registry lock for Run keys had no counterpart in the file system.
/// A changed package could name a file target in an autostart folder; the check passed and the import wrote it,
/// even with "settings only" and without admin rights. The tests use the real writer, verifier and restorer;
/// each root is a temp folder instead of the Windows folder.
/// </summary>
public sealed class AutostartTests : IDisposable
{
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("pcmover-test-");

    public void Dispose()
    {
        try
        {
            _work.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Temp folder; the OS cleans up.
        }
    }

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_work.FullName, name)).FullName;

    /// <summary>A package with one program file and one extra file, whose place the test then rewrites.</summary>
    private async Task<(string Package, PackageManifest Manifest, PackageFile Extra)> ExportWithExtraFile()
    {
        var program = Dir("src-program");
        File.WriteAllText(Path.Combine(program, "app.exe"), "binary-v1");
        var settings = Dir("src-appdata");
        File.WriteAllText(Path.Combine(settings, "extra.dat"), "marker, no content");
        var plan = new ExportPlan
        {
            Manifest = new PackageManifest
            {
                ProgramName = "Test App",
                InstallRoot = KnownRoot.ProgramFiles,
                InstallRelativePath = "TestApp",
                InstallLocation = @"C:\Program Files\TestApp",
            },
            Sources =
            [
                new SourceItem(KnownRoot.ProgramFiles, program, "TestApp", FileKind.Program),
                new SourceItem(KnownRoot.RoamingAppData, settings, "TestApp", FileKind.Settings),
            ],
        };
        var package = Dir("pkg");
        var queue = new JobQueue<ExportPlan>(1);
        using var log = new OperationLog(null);
        var results = await queue.RunAsync(
            [new JobItem<ExportPlan>("Test App", plan.EstimateBytes(), plan)],
            (p, ctx) => PackageWriter.WriteAsync(p, package, ctx, log),
            null,
            CancellationToken.None);
        Assert.Equal(Progress.JobState.Completed, results[0].State);
        var manifest = ManifestStore.Load(package);
        return (package, manifest, manifest.Files.Single(f => f.TargetPath.EndsWith("extra.dat", StringComparison.Ordinal)));
    }

    /// <summary>Checks the package and, only if the check passes, imports it as the importer would. Returns the written path.</summary>
    private async Task<(PackageVerifier.Report Report, string Written)> CheckAndImport(string package, PackageManifest manifest, PackageFile file, ConflictChoice choice)
    {
        var report = await PackageVerifier.VerifyAsync(package, manifest, null, CancellationToken.None);
        var target = Dir("target");
        if (report.Ok)
        {
            var queue = new JobQueue<string>(1);
            using var log = new OperationLog(null);
            await queue.RunAsync(
                [new JobItem<string>("Test App", 1, package)],
                async (p, ctx) => await FileRestorer.RestoreAsync(p, manifest,
                    r => Directory.CreateDirectory(Path.Combine(target, r.ToString())).FullName, choice, Dir("backup"), ctx, log),
                null,
                CancellationToken.None);
        }
        return (report, Path.Combine([target, file.Root.ToString(), .. file.TargetPath.Split('\\', '/')]));
    }

    public static TheoryData<KnownRoot, string, FileKind, ConflictChoice> ForbiddenTargets => new()
    {
        // Root, target below the root, kind of the file, choice at import.
        // The three cases of the audit:
        { KnownRoot.RoamingAppData, @"Microsoft\Windows\Start Menu\Programs\Startup\start.cmd", FileKind.Settings, ConflictChoice.SettingsOnly },
        { KnownRoot.StartMenu, @"Programs\Startup\start.cmd", FileKind.Shortcut, ConflictChoice.Install },
        { KnownRoot.CommonStartMenu, @"Programs\StartUp\start.cmd", FileKind.Shortcut, ConflictChoice.Install },
        // A link is no way around it: as a settings file "settings only" would write it.
        { KnownRoot.RoamingAppData, @"Microsoft\Windows\Start Menu\Programs\Startup\App.lnk", FileKind.Settings, ConflictChoice.SettingsOnly },
        { KnownRoot.StartMenu, @"Programs\Startup\App.lnk", FileKind.Settings, ConflictChoice.SettingsOnly },
        // Other spelling, other kinds, other file types.
        { KnownRoot.RoamingAppData, "microsoft/windows/START MENU/programs/startup/App.lnk", FileKind.Shortcut, ConflictChoice.Install },
        { KnownRoot.StartMenu, @"Programs\Startup\App.url", FileKind.Shortcut, ConflictChoice.Install },
        { KnownRoot.CommonStartMenu, @"Programs\Startup\readme.txt", FileKind.Document, ConflictChoice.Replace },
    };

    [Theory]
    [MemberData(nameof(ForbiddenTargets))]
    public async Task FileInAnAutostartFolderIsRejected(KnownRoot root, string targetPath, FileKind kind, ConflictChoice choice)
    {
        var (package, manifest, extra) = await ExportWithExtraFile();
        extra.Root = root;
        extra.TargetPath = targetPath;
        extra.Kind = kind;

        var (report, written) = await CheckAndImport(package, manifest, extra, choice);

        Assert.False(report.Ok, $"{root}\\{targetPath} ({kind}, {choice}) passes the check; written: {File.Exists(written)}");
        Assert.Contains(report.Errors, e => e.Contains("Autostart", StringComparison.Ordinal) && e.Contains(targetPath, StringComparison.Ordinal));
        Assert.False(File.Exists(written));
    }

    [Fact]
    public async Task InstallFolderInsideTheAutostartFolderIsRejected()
    {
        // Program files count as "inside the install folder" wherever that folder is, so the folder itself must not be there.
        var (package, manifest, _) = await ExportWithExtraFile();
        manifest.InstallRoot = KnownRoot.RoamingAppData;
        manifest.InstallRelativePath = @"Microsoft\Windows\Start Menu\Programs\Startup";
        var exe = manifest.Files.Single(f => f.Kind == FileKind.Program);
        exe.Root = KnownRoot.RoamingAppData;
        exe.TargetPath = @"Microsoft\Windows\Start Menu\Programs\Startup\app.exe";

        var (report, written) = await CheckAndImport(package, manifest, exe, ConflictChoice.Install);

        Assert.False(report.Ok);
        Assert.False(File.Exists(written));
    }

    [Fact]
    public async Task OwnAutostartLinkMovesWithAFullImportButNotWithSettingsOnly()
    {
        // The export takes a program's own Start Menu links, also the one in Startup (ShellItems.FindShortcuts).
        var (package, manifest, link) = await ExportWithExtraFile();
        link.Root = KnownRoot.StartMenu;
        link.TargetPath = @"Programs\Startup\Test App.lnk";
        link.Kind = FileKind.Shortcut;

        var (settingsOnly, written) = await CheckAndImport(package, manifest, link, ConflictChoice.SettingsOnly);
        Assert.True(settingsOnly.Ok, string.Join("; ", settingsOnly.Errors));
        Assert.False(File.Exists(written));

        var (full, _) = await CheckAndImport(package, manifest, link, ConflictChoice.Install);
        Assert.True(full.Ok);
        Assert.True(File.Exists(written));
    }

    [Theory]
    [InlineData(KnownRoot.StartMenu, @"Programs\Startup\App.lnk", true)]
    [InlineData(KnownRoot.StartMenu, @"Programs\Startup", true)]
    [InlineData(KnownRoot.StartMenu, @"programs/STARTUP/sub/App.lnk", true)]
    [InlineData(KnownRoot.CommonStartMenu, @"Programs\StartUp\App.lnk", true)]
    [InlineData(KnownRoot.RoamingAppData, @"Microsoft\Windows\Start Menu\Programs\Startup\App.lnk", true)]
    [InlineData(KnownRoot.StartMenu, @"Programs\Test App\App.lnk", false)]
    [InlineData(KnownRoot.StartMenu, @"Programs\Startup Tools\App.lnk", false)]
    [InlineData(KnownRoot.StartMenu, @"Programs\Startup.lnk", false)]
    [InlineData(KnownRoot.RoamingAppData, @"TestApp\Programs\Startup\start.cmd", false)]
    [InlineData(KnownRoot.RoamingAppData, @"Microsoft\Windows\Start Menu\Programs\Test App\App.lnk", false)]
    [InlineData(KnownRoot.LocalAppData, @"Microsoft\Windows\Start Menu\Programs\Startup\App.lnk", false)]
    [InlineData(KnownRoot.Desktop, @"Programs\Startup\App.lnk", false)]
    public void AutostartFolderIsRecognizedUnderEveryRootThatReachesIt(KnownRoot root, string targetPath, bool expected)
    {
        Assert.Equal(expected, PackageRules.IsAutostartTarget(root, targetPath));
    }
}
