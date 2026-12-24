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

    /// <summary>A package with a program file, a settings file and one extra file, whose place the test then rewrites.</summary>
    private async Task<(string Package, PackageManifest Manifest, PackageFile Extra)> ExportWithExtraFile()
    {
        var program = Dir("src-program");
        File.WriteAllText(Path.Combine(program, "app.exe"), "binary-v1");
        var settings = Dir("src-appdata");
        File.WriteAllText(Path.Combine(settings, "config.xml"), "<settings/>");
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

    private sealed record Import(PackageVerifier.Report Report, string TargetRoot, IReadOnlyList<string> Log)
    {
        public bool Wrote(KnownRoot root, string targetPath) =>
            File.Exists(Path.Combine([TargetRoot, root.ToString(), .. targetPath.Split('\\', '/')]));
    }

    /// <summary>Checks the package and, only if the check passes, restores it as the importer would.</summary>
    private async Task<Import> CheckAndImport(string package, PackageManifest manifest, ConflictChoice choice)
    {
        var report = await PackageVerifier.VerifyAsync(package, manifest, EmptyPc.Resolve, null, CancellationToken.None);
        var target = Dir($"target-{choice}");
        using var log = new OperationLog(null);
        if (report.Ok)
        {
            var queue = new JobQueue<string>(1);
            await queue.RunAsync(
                [new JobItem<string>("Test App", 1, package)],
                async (p, ctx) => await FileRestorer.RestoreAsync(p, manifest,
                    r => Directory.CreateDirectory(Path.Combine(target, r.ToString())).FullName, choice, Dir($"backup-{choice}"), ctx, log),
                null,
                CancellationToken.None);
        }
        return new Import(report, target, log.Lines);
    }

    public static TheoryData<KnownRoot, string, FileKind, ConflictChoice> LockedPlaces => new()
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
        // A German Windows has second names for Programs and Startup inside the Start Menu (junctions). The rules
        // hold above these names, so they need not know them.
        { KnownRoot.StartMenu, @"Programme\Autostart\start.cmd", FileKind.Settings, ConflictChoice.SettingsOnly },
        { KnownRoot.RoamingAppData, @"Microsoft\Windows\Start Menu\Programme\Autostart\start.cmd", FileKind.Settings, ConflictChoice.SettingsOnly },
        { KnownRoot.StartMenu, @"Programs\Autostart\start.cmd", FileKind.Shortcut, ConflictChoice.Install },
        // "Settings only" writes settings files, so a settings file has no business outside the AppData folders.
        { KnownRoot.Documents, @"WindowsPowerShell\Microsoft.PowerShell_profile.ps1", FileKind.Settings, ConflictChoice.SettingsOnly },
        { KnownRoot.ProgramFiles, @"OtherApp\other.exe", FileKind.Settings, ConflictChoice.SettingsOnly },
        { KnownRoot.Desktop, "start.cmd", FileKind.Settings, ConflictChoice.SettingsOnly },
        // "Settings only" may not overwrite another program that lives in AppData (review of P-9): a settings file
        // must lie in a folder of this program, as the export finds them (top folder or vendor\program).
        { KnownRoot.LocalAppData, @"Microsoft\WindowsApps\winget.exe", FileKind.Settings, ConflictChoice.SettingsOnly },
        { KnownRoot.LocalAppData, @"Microsoft\WindowsApps\python.exe", FileKind.Settings, ConflictChoice.SettingsOnly },
        { KnownRoot.LocalAppData, @"Microsoft\OneDrive\OneDrive.exe", FileKind.Settings, ConflictChoice.SettingsOnly },
        { KnownRoot.LocalAppData, @"Programs\Microsoft VS Code\Code.exe", FileKind.Settings, ConflictChoice.SettingsOnly },
        { KnownRoot.RoamingAppData, @"Microsoft\Excel\XLSTART\macro.xlam", FileKind.Settings, ConflictChoice.SettingsOnly },
        { KnownRoot.RoamingAppData, @"OtherApp\config.xml", FileKind.Settings, ConflictChoice.SettingsOnly },
        // The vendor level is not searched below Microsoft, so "Microsoft\<program name>" is no folder of the program.
        { KnownRoot.RoamingAppData, @"Microsoft\TestApp\config.xml", FileKind.Settings, ConflictChoice.SettingsOnly },
        // Documents and links go only where the export takes them from: as a "document" a package could overwrite any
        // program, because only program files must lie inside the install folder.
        { KnownRoot.ProgramFiles, @"OtherApp\other.exe", FileKind.Document, ConflictChoice.Install },
        { KnownRoot.ProgramFiles, @"OtherApp\other.exe", FileKind.Shortcut, ConflictChoice.Replace },
        { KnownRoot.ProgramFilesX86, @"OtherApp\other.exe", FileKind.Document, ConflictChoice.Replace },
        { KnownRoot.ProgramFiles, @"TestApp\app2.exe", FileKind.Document, ConflictChoice.Install },
        { KnownRoot.LocalAppData, @"Microsoft\WindowsApps\winget.exe", FileKind.Document, ConflictChoice.Install },
        { KnownRoot.RoamingAppData, @"TestApp\App.lnk", FileKind.Shortcut, ConflictChoice.Install },
        { KnownRoot.Documents, @"TestApp\App.lnk", FileKind.Shortcut, ConflictChoice.Install },
        // A document lies in the program's own folder: PowerShell runs its profile at every start.
        { KnownRoot.Documents, @"WindowsPowerShell\Microsoft.PowerShell_profile.ps1", FileKind.Document, ConflictChoice.Install },
        { KnownRoot.Documents, @"PowerShell\Microsoft.PowerShell_profile.ps1", FileKind.Document, ConflictChoice.Replace },
        { KnownRoot.Documents, @"OtherApp\notes.txt", FileKind.Document, ConflictChoice.Install },
        { KnownRoot.Documents, "notes.txt", FileKind.Document, ConflictChoice.Install },
        // A number in the manifest that stands for no kind must not slip past the rules for the known ones.
        { KnownRoot.ProgramFiles, @"OtherApp\other.exe", (FileKind)99, ConflictChoice.Install },
        { KnownRoot.Documents, @"TestApp\notes.txt", (FileKind)(-1), ConflictChoice.Replace },
    };

    [Theory]
    [MemberData(nameof(LockedPlaces))]
    public async Task FileInALockedPlaceIsLeftOutAndReported(KnownRoot root, string targetPath, FileKind kind, ConflictChoice choice)
    {
        var (package, manifest, extra) = await ExportWithExtraFile();
        extra.Root = root;
        extra.TargetPath = targetPath;
        extra.Kind = kind;

        var import = await CheckAndImport(package, manifest, choice);

        Assert.False(import.Wrote(root, targetPath), $"{root}\\{targetPath} ({kind}, {choice}) was written");
        Assert.Contains(import.Report.BlockedFiles, f => f.StartsWith($"{root}\\{targetPath} (", StringComparison.Ordinal));
        Assert.Contains(import.Log, l => l.Contains($" BLOCKED {root}\\{targetPath}", StringComparison.Ordinal));
        // The rest of the package is imported: one locked file does not strand the settings.
        Assert.True(import.Report.Ok, string.Join("; ", import.Report.Errors));
        Assert.True(import.Wrote(KnownRoot.RoamingAppData, @"TestApp\config.xml"));
    }

    [Fact]
    public async Task SettingsFileInAnInstallFolderOnTheSystemDriveIsLeftOut()
    {
        // A folder on the system drive can be a second name for the user profile (German Windows:
        // "Dokumente und Einstellungen"). As install folder it passed every check, and with "settings only" a
        // settings file below it landed in the autostart folder.
        var (package, manifest, extra) = await ExportWithExtraFile();
        const string startMenu = @"Dokumente und Einstellungen\me\AppData\Roaming\Microsoft\Windows\Start Menu\Programs";
        manifest.InstallRoot = KnownRoot.SystemDrive;
        manifest.InstallRelativePath = startMenu;
        manifest.Files.RemoveAll(f => f.Kind == FileKind.Program);
        extra.Root = KnownRoot.SystemDrive;
        extra.TargetPath = startMenu + @"\Startup\start.cmd";
        extra.Kind = FileKind.Settings;

        var import = await CheckAndImport(package, manifest, ConflictChoice.SettingsOnly);

        Assert.False(import.Wrote(extra.Root, extra.TargetPath));
        Assert.Single(import.Report.BlockedFiles);
    }

    [Theory]
    [InlineData(KnownRoot.SystemDrive, @"Windows\System32\evil.dll", FileKind.Settings)]
    [InlineData(KnownRoot.StartMenu, @"Programs\Startup\app.exe", FileKind.Program)]
    [InlineData(KnownRoot.Desktop, "app.exe", FileKind.Program)]
    public async Task TargetOutsideTheInstallFolderStillRejectsThePackage(KnownRoot root, string targetPath, FileKind kind)
    {
        // Leaving a file out is for places an export may have swept up. A system-drive or program file outside the
        // install folder shows a changed package: nothing of it is imported, as before.
        var (package, manifest, extra) = await ExportWithExtraFile();
        extra.Root = root;
        extra.TargetPath = targetPath;
        extra.Kind = kind;

        var import = await CheckAndImport(package, manifest, ConflictChoice.Install);

        Assert.Contains(import.Report.Errors, e => e.Contains("außerhalb des Installationsordners", StringComparison.Ordinal));
        Assert.False(import.Wrote(KnownRoot.RoamingAppData, @"TestApp\config.xml"));
    }

    [Fact]
    public void FileTheImportLeavesOutIsNoProgramFileOfThePackage()
    {
        // Services and tasks may only run program files of the package; a file that is never checked or written is none.
        var manifest = new PackageManifest { ProgramName = "Test App", InstallRoot = KnownRoot.RoamingAppData, InstallRelativePath = @"Microsoft\Windows" };
        manifest.Files.Add(new PackageFile { Root = KnownRoot.RoamingAppData, TargetPath = @"Microsoft\Windows\Start Menu\Programs\Startup\x.exe", Kind = FileKind.Program });
        manifest.Files.Add(new PackageFile { Root = KnownRoot.RoamingAppData, TargetPath = @"Microsoft\Windows\app.exe", Kind = FileKind.Program });

        Assert.Equal(["app.exe"], PackageRules.PackagedProgramFiles(manifest, EmptyPc.Resolve));
    }

    [Theory]
    [InlineData(@"Microsoft\Windows\Start Menu\Programs\Startup")]
    [InlineData(@"Microsoft\Windows\Start Menu")]
    [InlineData(@"microsoft/windows/start menu/Programme/App")]
    [InlineData(@"Microsoft\Windows")]
    [InlineData("Microsoft")]
    public async Task InstallFolderInTheStartMenuIsRejected(string installFolder)
    {
        // Program files count as "inside the install folder" wherever that folder is, and a PATH entry names it.
        var (package, manifest, _) = await ExportWithExtraFile();
        manifest.InstallRoot = KnownRoot.RoamingAppData;
        manifest.InstallRelativePath = installFolder;
        manifest.Files.RemoveAll(f => f.Kind == FileKind.Program);

        var import = await CheckAndImport(package, manifest, ConflictChoice.Install);

        Assert.Contains(import.Report.Errors, e => e.Contains("Startmenü", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OwnAutostartLinkMovesWithAFullImportButNotWithSettingsOnly()
    {
        // The export takes a program's own Start Menu links, also the one in Startup (ShellItems.FindShortcuts).
        var (package, manifest, link) = await ExportWithExtraFile();
        link.Root = KnownRoot.StartMenu;
        link.TargetPath = @"Programs\Startup\Test App.lnk";
        link.Kind = FileKind.Shortcut;

        var settingsOnly = await CheckAndImport(package, manifest, ConflictChoice.SettingsOnly);
        var full = await CheckAndImport(package, manifest, ConflictChoice.Install);

        Assert.Empty(settingsOnly.Report.BlockedFiles);
        Assert.False(settingsOnly.Wrote(link.Root, link.TargetPath));
        Assert.True(full.Wrote(link.Root, link.TargetPath));
    }

    // Two entries for one target: the log keeps one line per target, so it said "blocked" for a file that was written.
    [Theory]
    [InlineData(KnownRoot.StartMenu, @"Programs\Test App.lnk", KnownRoot.StartMenu, @"Programs\Test App.lnk")]
    [InlineData(KnownRoot.StartMenu, @"Programs\Test App.lnk", KnownRoot.StartMenu, "programs/TEST APP.LNK")]
    [InlineData(KnownRoot.RoamingAppData, @"TestApp\a.dat", KnownRoot.LocalAppData, @"TestApp\a.dat")]
    public async Task TwoEntriesForTheSameTargetAreRejected(KnownRoot root, string targetPath, KnownRoot secondRoot, string secondPath)
    {
        var (package, manifest, first) = await ExportWithExtraFile();
        (first.Root, first.TargetPath, first.Kind) = (root, targetPath, FileKind.Settings);
        manifest.Files.Add(new PackageFile { PackagePath = first.PackagePath, Size = first.Size, Sha256 = first.Sha256, Root = secondRoot, TargetPath = secondPath, Kind = FileKind.Shortcut });

        // Both AppData roots in one folder: what counts is the file on this PC, not how the package names it.
        var report = await PackageVerifier.VerifyAsync(package, manifest, r => EmptyPc.Resolve(r is KnownRoot.LocalAppData ? KnownRoot.RoamingAppData : r), null, CancellationToken.None);

        Assert.Contains(report.Errors, e => e.Contains("mehrfach", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SameNameBelowTwoRootsIsNoDuplicate()
    {
        var (package, manifest, first) = await ExportWithExtraFile();
        manifest.Files.Add(new PackageFile { PackagePath = first.PackagePath, Size = first.Size, Sha256 = first.Sha256, Root = KnownRoot.LocalAppData, TargetPath = first.TargetPath, Kind = FileKind.Settings });
        Assert.True((await CheckAndImport(package, manifest, ConflictChoice.Install)).Report.Ok);
    }

    [Theory]
    [InlineData(KnownRoot.StartMenu, @"Programs\Test App\App.lnk", FileKind.Shortcut)]
    [InlineData(KnownRoot.CommonStartMenu, @"Programs\Test App\App.LNK", FileKind.Shortcut)]
    [InlineData(KnownRoot.Desktop, "Test App.lnk", FileKind.Shortcut)]
    [InlineData(KnownRoot.RoamingAppData, @"TestApp\Programs\Startup\start.cmd", FileKind.Settings)]
    [InlineData(KnownRoot.RoamingAppData, @"Vendor\TestApp\config.ini", FileKind.Settings)]
    [InlineData(KnownRoot.LocalAppData, @"Programs\TestApp\app.exe", FileKind.Program)]
    [InlineData(KnownRoot.LocalAppData, @"TestApp\cache.dat", FileKind.Settings)]
    [InlineData(KnownRoot.LocalLowAppData, @"TestApp\save.dat", FileKind.Settings)]
    [InlineData(KnownRoot.Documents, @"TestApp\notes.txt", FileKind.Document)]
    [InlineData(KnownRoot.ProgramFiles, @"TestApp\app.exe", FileKind.Program)]
    public void PlacesTheExportUsesStayOpen(KnownRoot root, string targetPath, FileKind kind)
    {
        Assert.Null(PackageRules.BlockedPlace(TestAppManifest, new PackageFile { Root = root, TargetPath = targetPath, Kind = kind }, EmptyPc.Resolve));
    }

    private static readonly PackageManifest TestAppManifest = new() { ProgramName = "Test App" };

    [Fact]
    public void StartMenuRuleHoldsOnlyAtFolderBoundaries() =>
        // "Start MenuX" is no Start Menu. A program file, because settings files below Microsoft\ are left out anyway.
        Assert.Null(PackageRules.BlockedPlace(TestAppManifest, new PackageFile { Root = KnownRoot.RoamingAppData, TargetPath = @"Microsoft\Windows\Start MenuX\a.dat", Kind = FileKind.Program }, EmptyPc.Resolve));

    [Theory]
    [InlineData("Test App", @"testapp/config.ini", true)]
    [InlineData("Test App", @"vendor/TESTAPP/config.ini", true)]
    [InlineData("Test App", @"MICROSOFT/TestApp/x.dat", false)]
    [InlineData("Test App", @"config.ini", false)]
    // A program named like its vendor claims nothing (ProgramKeywords).
    [InlineData("Microsoft 365", @"Microsoft\WindowsApps\winget.exe", false)]
    [InlineData("Microsoft 365", @"Microsoft\Excel\XLSTART\macro.xlam", false)]
    // Folders shared by many programs are neither a program folder nor a vendor level.
    [InlineData("Programs", @"Programs\Microsoft VS Code\Code.exe", false)]
    [InlineData("Packages", @"Packages\Some.App_8wekyb3d8bbwe\LocalState\a.dat", false)]
    [InlineData("Temp", @"Temp\x.cmd", false)]
    // Nor one level deeper: a package that calls itself like such a folder would reach into other programs.
    [InlineData("Packages", @"Discord\packages\RELEASES", false)]
    [InlineData("Programs", @"Anwendungsdaten\Programs\Microsoft VS Code\Code.exe", false)]
    [InlineData("Temp", "Vendor/TEMP/x.cmd", false)]
    [InlineData("Microsoft", @"Vendor\Microsoft\a.dat", false)]
    [InlineData("Test App", @"Programs\TestApp\app.exe", false)]
    [InlineData("Test App", @"Packages\TestApp\a.dat", false)]
    [InlineData("Test App", @"Temp\TestApp\a.dat", false)]
    public void SettingsFileMustLieInAFolderOfTheProgram(string programName, string targetPath, bool allowed)
    {
        var manifest = new PackageManifest { ProgramName = programName };
        var reason = PackageRules.BlockedPlace(manifest, new PackageFile { Root = KnownRoot.LocalAppData, TargetPath = targetPath, Kind = FileKind.Settings }, EmptyPc.Resolve);
        Assert.True((reason is null) == allowed, reason ?? "allowed");
    }

    [Theory]
    [InlineData("Test App", @"testapp/sub/notes.txt", true)]
    [InlineData("Test App", @"Test App\notes.txt", true)]
    // The program PowerShell keeps its own folder; the other one belongs to Windows, whatever the package calls itself.
    [InlineData("PowerShell 7-x64", @"PowerShell\Microsoft.PowerShell_profile.ps1", true)]
    [InlineData("Windows PowerShell", @"WindowsPowerShell\Microsoft.PowerShell_profile.ps1", false)]
    [InlineData("WindowsPowerShell", @"windowspowershell/profile.ps1", false)]
    // The export looks at the top folders only.
    [InlineData("Test App", @"Vendor\TestApp\notes.txt", false)]
    // A file that is named like the program is in no folder.
    [InlineData("Test App", "TestApp", false)]
    public void DocumentMustLieInTheFolderOfTheProgram(string programName, string targetPath, bool allowed)
    {
        var manifest = new PackageManifest { ProgramName = programName };
        var reason = PackageRules.BlockedPlace(manifest, new PackageFile { Root = KnownRoot.Documents, TargetPath = targetPath, Kind = FileKind.Document }, EmptyPc.Resolve);
        Assert.True((reason is null) == allowed, reason ?? "allowed");
    }
}
