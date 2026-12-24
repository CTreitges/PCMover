using System.Diagnostics;
using System.Security.Cryptography;
using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Safety;

namespace PCMover.Core.Tests;

/// <summary>
/// A German Windows has second names for its folders: C:\Programme is a junction to C:\Program Files and
/// C:\Dokumente und Einstellungen one to C:\Users. A changed package that names them as install folder passed every
/// rule, because the rules compare names. The tests build such a drive with real junctions in a temp folder (symbolic
/// links on Linux) and use the real verifier and restorer.
/// </summary>
public sealed class FolderLinkTests : IDisposable
{
    private const string Startup = @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup";

    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("pcmover-test-");
    private readonly PackageManifest _manifest = new() { ProgramName = "Test App" };
    private readonly List<string> _links = [];

    public FolderLinkTests()
    {
        Directory.CreateDirectory(OnDrive(@"Users\me\" + Startup));
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(OnDrive(@"Program Files\AndereApp")).FullName, "app.exe"), "other program");
        MakeFolderLink(OnDrive("Dokumente und Einstellungen"), OnDrive("Users"));
        MakeFolderLink(OnDrive("Programme"), OnDrive("Program Files"));
    }

    public void Dispose()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // The links first, each by itself: the recursive delete would unmount a junction, which only an admin may do.
                _links.ForEach(Directory.Delete);
            }
            // Removes a link itself, never what it points to.
            _work.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Temp folder; the OS cleans up.
        }
    }

    private string Dir(string name) => Directory.CreateDirectory(Path.Combine(_work.FullName, name)).FullName;

    /// <summary>A path on the drive C:\ of the test, which is a temp folder.</summary>
    private string OnDrive(string relative) => Path.Combine([_work.FullName, "C", .. relative.Split('\\')]);

    private string Root(KnownRoot root) => OnDrive(root switch
    {
        KnownRoot.SystemDrive => "",
        KnownRoot.ProgramFiles => "Program Files",
        KnownRoot.RoamingAppData => @"Users\me\AppData\Roaming",
        KnownRoot.LocalAppData => @"Users\me\AppData\Local",
        KnownRoot.StartMenu => @"Users\me\AppData\Roaming\Microsoft\Windows\Start Menu",
        KnownRoot.CommonStartMenu => @"ProgramData\Microsoft\Windows\Start Menu",
        _ => $@"Users\me\{root}",
    });

    /// <summary>A junction as Windows sets them up; unlike a symbolic link it needs no admin rights.</summary>
    private void MakeFolderLink(string link, string target)
    {
        if (!_links.Contains(target))
        {
            Directory.CreateDirectory(target);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (OperatingSystem.IsWindows())
        {
            using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
            mklink.StandardOutput.ReadToEnd();
            mklink.WaitForExit();
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint), $"no folder link: {link}");
        _links.Add(link);
    }

    private void AddFile(KnownRoot root, string targetPath, FileKind kind)
    {
        var name = $"{_manifest.Files.Count}.dat";
        var content = $"from the package: {targetPath}";
        File.WriteAllText(Path.Combine(Dir("pkg"), name), content);
        _manifest.Files.Add(new PackageFile
        {
            PackagePath = name,
            Root = root,
            TargetPath = targetPath,
            Kind = kind,
            Size = content.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(Dir("pkg"), name)))),
        });
    }

    private void InstallInto(KnownRoot root, string installFolder)
    {
        _manifest.InstallRoot = root;
        _manifest.InstallRelativePath = installFolder;
        AddFile(root, installFolder + @"\app.exe", FileKind.Program);
    }

    private Task<PackageVerifier.Report> Verify() =>
        PackageVerifier.VerifyAsync(Dir("pkg"), _manifest, Root, null, CancellationToken.None);

    private async Task<IReadOnlyList<string>> Restore()
    {
        using var log = new OperationLog(null);
        var results = await new JobQueue<string>(1).RunAsync(
            [new JobItem<string>("Test App", 1, Dir("pkg"))],
            async (p, ctx) => await FileRestorer.RestoreAsync(p, _manifest, Root, ConflictChoice.Install, Dir("backup"), ctx, log),
            null,
            CancellationToken.None);
        Assert.Equal(Progress.JobState.Completed, results[0].State);
        return log.Lines;
    }

    /// <summary>Checks the package and, only if the check passes, restores it as the importer would.</summary>
    private async Task<(PackageVerifier.Report Report, IReadOnlyList<string> Log)> CheckAndImport()
    {
        var report = await Verify();
        return (report, report.Ok ? await Restore() : []);
    }

    /// <summary>Files from the package anywhere on the drive; the search does not follow links.</summary>
    private string[] Written() =>
        [.. Directory.EnumerateFiles(OnDrive(""), "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Where(f => File.ReadAllText(f).StartsWith("from the package", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(OnDrive(""), f).Replace('/', '\\'))
            .Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData(@"Dokumente und Einstellungen\me\" + Startup)]
    [InlineData(@"Dokumente und Einstellungen\me\App")]
    [InlineData(@"Programme\AndereApp")]
    [InlineData(@"Programme\NewApp\bin")]
    [InlineData("Programme")]
    public async Task InstallFolderBehindAFolderLinkOnTheSystemDriveIsRejected(string installFolder)
    {
        InstallInto(KnownRoot.SystemDrive, installFolder);

        var (report, _) = await CheckAndImport();

        Assert.Empty(Written());
        Assert.Contains(report.Errors, e => e.StartsWith($"Installationsordner „{installFolder}“", StringComparison.Ordinal) && e.Contains("Ordner-Verknüpfung", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RestorerItselfLeavesOutFilesBehindAFolderLink()
    {
        // The rule holds at the write, whatever the caller checked before.
        InstallInto(KnownRoot.SystemDrive, @"Programme\AndereApp");

        var log = await Restore();

        Assert.Empty(Written());
        Assert.Contains(log, l => l.Contains(@" BLOCKED SystemDrive\Programme\AndereApp\app.exe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FolderLinkBelowTheInstallFolderBlocksOnlyTheFilesBehindIt()
    {
        MakeFolderLink(OnDrive(@"Tools\Foo\plugins"), OnDrive(@"Users\me\plugins"));
        InstallInto(KnownRoot.SystemDrive, @"Tools\Foo");
        AddFile(KnownRoot.SystemDrive, @"Tools\Foo\plugins\deep\svc.exe", FileKind.Program);
        _manifest.Services.Add(new ServiceEntry { Name = "InPlace", ExecutableRelativeToInstall = "app.exe" });
        _manifest.Services.Add(new ServiceEntry { Name = "BehindLink", ExecutableRelativeToInstall = @"plugins\deep\svc.exe" });

        var (report, log) = await CheckAndImport();

        Assert.Equal([@"Tools\Foo\app.exe"], Written());
        Assert.True(report.Ok, string.Join("; ", report.Errors));
        Assert.StartsWith(@"SystemDrive\Tools\Foo\plugins\deep\svc.exe (", Assert.Single(report.BlockedFiles), StringComparison.Ordinal);
        Assert.Contains(log, l => l.Contains(@" BLOCKED SystemDrive\Tools\Foo\plugins\deep\svc.exe", StringComparison.Ordinal));
        // A file that is left out is no program file of the package, so no service may run what lies there instead.
        Assert.Equal(["Dienst BehindLink"], report.ExternalCommands);
        Assert.Equal(["app.exe"], report.ProgramFiles);
    }

    [Theory]
    [InlineData(KnownRoot.StartMenu, @"Programme\Test App\App.lnk")]
    [InlineData(KnownRoot.CommonStartMenu, @"Programme\Autostart\App.lnk")]
    [InlineData(KnownRoot.Desktop, @"Programme\App.lnk")]
    [InlineData(KnownRoot.CommonDesktop, @"Programme\App.lnk")]
    public async Task ShortcutBehindAFolderLinkIsLeftOutAndReported(KnownRoot root, string targetPath)
    {
        MakeFolderLink(Path.Combine(Root(root), "Programme"), OnDrive(@"Users\me\elsewhere"));
        AddFile(root, targetPath, FileKind.Shortcut);
        AddFile(KnownRoot.RoamingAppData, @"TestApp\config.xml", FileKind.Settings);

        var (report, log) = await CheckAndImport();

        // The rest of the package is imported: one locked file does not strand the settings.
        Assert.Equal([@"Users\me\AppData\Roaming\TestApp\config.xml"], Written());
        Assert.True(report.Ok, string.Join("; ", report.Errors));
        Assert.StartsWith($"{root}\\{targetPath} (", Assert.Single(report.BlockedFiles), StringComparison.Ordinal);
        Assert.Contains(log, l => l.Contains($" BLOCKED {root}\\{targetPath}", StringComparison.Ordinal));
    }

    // The user moved Documents, AppData and the desktop to folders right below C:\. There a program folder on the system
    // drive would reach what the rules for these places lock (profile of PowerShell, XLSTART, autostart).
    [Theory]
    [InlineData(@"Daten\Dokumente\WindowsPowerShell", false)]
    [InlineData(@"Daten\Roaming\Microsoft\Excel\XLSTART", false)]
    [InlineData(@"Daten\Schreibtisch", false)]
    [InlineData("Daten", false)]
    // The same behind a junction: Windows names a folder in the profile, the files lie elsewhere.
    [InlineData(@"Verlegt\Local\Foo", false)]
    [InlineData(@"Daten\Programme\Foo", true)]
    [InlineData(@"Datenbank", true)]
    public void InstallFolderOnTheSystemDriveIsNoFolderOfTheUser(string installFolder, bool allowed)
    {
        MakeFolderLink(OnDrive(@"Users\me\LocalLink"), OnDrive(@"Verlegt\Local"));
        string Moved(KnownRoot root) => root switch
        {
            KnownRoot.Documents => OnDrive(@"Daten\Dokumente"),
            KnownRoot.RoamingAppData => OnDrive(@"Daten\Roaming"),
            KnownRoot.Desktop => OnDrive(@"Daten\Schreibtisch"),
            KnownRoot.LocalAppData => OnDrive(@"Users\me\LocalLink"),
            // A redirected folder Windows cannot reach has no path.
            KnownRoot.LocalLowAppData => "",
            _ => Root(root),
        };

        var problem = PackageRules.CheckInstallFolder(new PackageManifest { InstallRoot = KnownRoot.SystemDrive, InstallRelativePath = installFolder }, Moved);

        Assert.True((problem is null) == allowed, problem ?? "allowed");
    }

    // Windows has such links itself: Documents\Eigene Bilder leads to Pictures. A package can be named like one.
    [Theory]
    [InlineData("Eigene Bilder", "Eigene Bilder", @"Eigene Bilder\Urlaub\a.jpg")]
    [InlineData("Test App", @"TestApp\Bilder", @"TestApp\Bilder\a.jpg")]
    public async Task DocumentBehindAFolderLinkIsLeftOutAndReported(string program, string link, string targetPath)
    {
        _manifest.ProgramName = program;
        MakeFolderLink(Path.Combine([Root(KnownRoot.Documents), .. link.Split('\\')]), OnDrive(@"Users\me\Pictures"));
        AddFile(KnownRoot.Documents, targetPath, FileKind.Document);

        var (report, log) = await CheckAndImport();

        Assert.Empty(Written());
        Assert.True(report.Ok, string.Join("; ", report.Errors));
        Assert.Contains("Ordner-Verknüpfung", Assert.Single(report.BlockedFiles), StringComparison.Ordinal);
        Assert.Contains(log, l => l.Contains($@" BLOCKED Documents\{targetPath}", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(KnownRoot.RoamingAppData, "TestApp", @"TestApp\config.xml", FileKind.Settings)]
    [InlineData(KnownRoot.LocalAppData, "TestApp", @"TestApp\cache\a.dat", FileKind.Settings)]
    [InlineData(KnownRoot.LocalAppData, "Programs", @"Programs\TestApp\app.exe", FileKind.Program)]
    [InlineData(KnownRoot.ProgramFiles, "TestApp", @"TestApp\app.exe", FileKind.Program)]
    public async Task FolderTheUserMovedToAnotherDriveStillWorks(KnownRoot root, string movedFolder, string targetPath, FileKind kind)
    {
        // Users keep large AppData and program folders on another drive and leave a junction behind.
        var otherDrive = Dir("D");
        MakeFolderLink(Path.Combine(Root(root), movedFolder), Path.Combine(otherDrive, "moved"));
        if (kind == FileKind.Program)
        {
            _manifest.InstallRoot = root;
            _manifest.InstallRelativePath = targetPath[..targetPath.LastIndexOf('\\')];
        }
        AddFile(root, targetPath, kind);

        var (report, _) = await CheckAndImport();

        Assert.True(report.Ok, string.Join("; ", report.Errors));
        Assert.Empty(report.BlockedFiles);
        Assert.True(File.Exists(Path.Combine([otherDrive, "moved", .. targetPath[(movedFolder.Length + 1)..].Split('\\')])));
    }

    [Theory]
    // As on a German Windows: AppData\Local\Anwendungsdaten leads back to AppData\Local.
    [InlineData("Anwendungsdaten", KnownRoot.LocalAppData, KnownRoot.LocalAppData, "", @"Programs\Microsoft VS Code\Code.exe")]
    [InlineData("Anwendungsdaten", KnownRoot.LocalAppData, KnownRoot.LocalAppData, "", @"Microsoft\WindowsApps\winget.exe")]
    // The same rule for a link to a folder inside AppData, to the other AppData folder and to one around both.
    [InlineData("Test App", KnownRoot.LocalAppData, KnownRoot.LocalAppData, "Programs", @"TestApp\app.exe")]
    [InlineData("Test App", KnownRoot.RoamingAppData, KnownRoot.LocalAppData, "", @"TestApp\a.dat")]
    [InlineData("Local", KnownRoot.LocalAppData, KnownRoot.Documents, "..", @"Local\Programs\app.exe")]
    public async Task SettingsBehindASecondNameOfAppDataAreLeftOut(string program, KnownRoot root, KnownRoot linkRoot, string linkFolder, string behindTheLink)
    {
        _manifest.ProgramName = program;
        MakeFolderLink(Path.Combine(Root(root), "Anwendungsdaten"), Path.GetFullPath(Path.Combine(Root(linkRoot), linkFolder)));
        AddFile(root, @"Anwendungsdaten\" + behindTheLink, FileKind.Settings);

        var (report, log) = await CheckAndImport();

        Assert.Empty(Written());
        Assert.True(report.Ok, string.Join("; ", report.Errors));
        Assert.Contains("Ordner-Verknüpfung", Assert.Single(report.BlockedFiles), StringComparison.Ordinal);
        Assert.Contains(log, l => l.Contains($@" BLOCKED {root}\Anwendungsdaten\", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(@"Users\you\AppData\Local", "")]
    [InlineData(@"Users\you", @"AppData\Local")]
    public void SecondNameIsAlsoFoundWhenAppDataLiesOnAnotherDrive(string movedFolder, string belowIt)
    {
        // AppData\Local or the whole profile is a junction to another drive, and the second name gives the real place there.
        var local = OnDrive(@"Users\you\AppData\Local");
        var realLocal = Path.Combine([Dir("D"), .. belowIt.Split('\\')]);
        MakeFolderLink(OnDrive(movedFolder), Dir("D"));
        MakeFolderLink(Path.Combine(realLocal, "Anwendungsdaten"), realLocal);
        MakeFolderLink(Path.Combine(realLocal, "Moved"), Dir("E"));
        PackageFile Settings(string path) => new() { Root = KnownRoot.LocalAppData, TargetPath = path, Kind = FileKind.Settings };
        string Resolve(KnownRoot root) => root == KnownRoot.LocalAppData ? local : EmptyPc.Resolve(root);

        Assert.Contains("Ordner-Verknüpfung", PackageRules.BlockedPlace(new PackageManifest { ProgramName = "Anwendungsdaten" }, Settings(@"Anwendungsdaten\Programs\app.exe"), Resolve), StringComparison.Ordinal);
        // The folder the user moved further still works.
        Assert.Null(PackageRules.BlockedPlace(new PackageManifest { ProgramName = "Moved" }, Settings(@"Moved\a.dat"), Resolve));
    }

    [Fact]
    public void SecondNameThroughAnotherLinkIsFound()
    {
        // The first link names a place outside AppData, only the end of the chain lies in it.
        var local = Dir("Local");
        MakeFolderLink(Path.Combine(Dir("Elsewhere"), "Back"), local);
        MakeFolderLink(Path.Combine(local, "Chain"), Path.Combine(Dir("Elsewhere"), "Back"));
        Assert.Contains("Ordner-Verknüpfung", BlockedBelow(local, "Chain"), StringComparison.Ordinal);
    }

    [Fact]
    public void LinksInACircleAreLeftOut()
    {
        var local = Dir("Local");
        MakeFolderLink(Path.Combine(local, "Circle"), Path.Combine(local, "Other"));
        Directory.Delete(Path.Combine(local, "Other"));
        MakeFolderLink(Path.Combine(local, "Other"), Path.Combine(local, "Circle"));
        Assert.Contains("Ordner-Verknüpfung", BlockedBelow(local, "Circle"), StringComparison.Ordinal);
    }

    [Fact]
    public void AnAppDataFolderThatIsNotThereDoesNotStopTheCheck()
    {
        // Windows gives an empty path for a redirected folder it cannot reach; EmptyPc has no such case.
        var local = Dir("Local");
        MakeFolderLink(Path.Combine(local, "Moved"), Dir("E"));
        Assert.Null(BlockedBelow(local, "Moved", roaming: ""));
    }

    private static string? BlockedBelow(string local, string folder, string? roaming = null) =>
        PackageRules.BlockedPlace(new PackageManifest { ProgramName = folder }, new PackageFile { Root = KnownRoot.LocalAppData, TargetPath = folder + @"\Sub\a.dat", Kind = FileKind.Settings },
            root => root switch { KnownRoot.LocalAppData => local, KnownRoot.RoamingAppData => roaming ?? EmptyPc.Resolve(root), _ => EmptyPc.Resolve(root) });

    [Fact]
    public async Task InstallFolderBehindASecondNameOfAppDataIsRejected()
    {
        MakeFolderLink(Path.Combine(Root(KnownRoot.LocalAppData), "Anwendungsdaten"), Root(KnownRoot.LocalAppData));
        InstallInto(KnownRoot.LocalAppData, @"Anwendungsdaten\Programs\AndereApp");

        var (report, _) = await CheckAndImport();

        Assert.Empty(Written());
        Assert.Contains(report.Errors, e => e.Contains("Ordner-Verknüpfung", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RootThatIsItselfAFolderLinkStillWorks()
    {
        // The root is where this PC says its desktop is; only folders the package names are in question.
        var otherDrive = Dir("D");
        MakeFolderLink(Root(KnownRoot.Desktop), otherDrive);
        AddFile(KnownRoot.Desktop, "Test App.lnk", FileKind.Shortcut);

        var (report, _) = await CheckAndImport();

        Assert.Empty(report.BlockedFiles);
        Assert.True(File.Exists(Path.Combine(otherDrive, "Test App.lnk")));
    }

    [Theory]
    [InlineData("Tools\u0001\\Foo")]
    [InlineData("0123456789", 30)]
    public async Task InstallFolderWindowsCannotNameIsAnErrorAndNoCrash(string name, int repeat = 1)
    {
        _manifest.InstallRoot = KnownRoot.SystemDrive;
        _manifest.InstallRelativePath = string.Concat(Enumerable.Repeat(name, repeat));

        Assert.StartsWith("Installationsordner", Assert.Single((await Verify()).Errors), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OwnFolderOnTheSystemDriveStillWorks()
    {
        Directory.CreateDirectory(OnDrive("Tools"));
        InstallInto(KnownRoot.SystemDrive, @"Tools\Foo");

        var (report, _) = await CheckAndImport();

        Assert.True(report.Ok, string.Join("; ", report.Errors));
        Assert.Equal([@"Tools\Foo\app.exe"], Written());
    }
}
