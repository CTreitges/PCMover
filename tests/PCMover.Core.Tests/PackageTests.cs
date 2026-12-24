using PCMover.Core.Safety;
using System.Text.Json;
using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;

namespace PCMover.Core.Tests;

public sealed class PackageTests : IDisposable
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

    private (string Source, ExportPlan Plan) MakeProgram()
    {
        var program = Dir("src-program");
        File.WriteAllText(Path.Combine(program, "app.exe"), "binary-v1");
        Directory.CreateDirectory(Path.Combine(program, "plugins"));
        File.WriteAllText(Path.Combine(program, "plugins", "p.dll"), "plugin");
        var settings = Dir("src-appdata");
        File.WriteAllText(Path.Combine(settings, "config.xml"), "<marker>PCMOVER-MARKER-42</marker>");

        var plan = new ExportPlan
        {
            Manifest = new PackageManifest
            {
                ProgramName = "Test App",
                WingetId = "Test.App",
                InstallRoot = KnownRoot.ProgramFiles,
                InstallRelativePath = "TestApp",
                InstallLocation = @"C:\Program Files\TestApp",
                RegistryRoots = [@"HKCU\Software\TestApp"],
                Services = [new ServiceEntry { Name = "TestSvc", ExecutableRelativeToInstall = "app.exe" }],
                ScheduledTasks = [new TaskEntry { Name = "TestTask", ExecutableRelativeToInstall = "app.exe" }],
            },
            Sources =
            [
                new SourceItem(KnownRoot.ProgramFiles, program, "TestApp", FileKind.Program),
                new SourceItem(KnownRoot.RoamingAppData, settings, "TestApp", FileKind.Settings),
            ],
            Registry = new RegistryDump
            {
                Keys = [new RegistryKeyDump { Path = @"HKCU\Software\TestApp", Values = [new RegistryValueDump { Name = "Marker", Data = "42" }] }],
            },
            TaskXml = new Dictionary<string, string> { ["TestTask"] = TaskXml(@"C:\Program Files\TestApp\app.exe") },
        };
        return (program, plan);
    }

    private static string TaskXml(string command) =>
        $"""<?xml version="1.0" encoding="UTF-16"?><Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Actions Context="Author"><Exec><Command>"{command}"</Command><Arguments>task</Arguments></Exec></Actions></Task>""";

    [Fact]
    public async Task SystemDriveFilesOutsideTheInstallFolderAreRejected()
    {
        // Attack from review round 1: root SystemDrive + Windows\System32 with a matching hash.
        var (_, plan) = MakeProgram();
        var package = await Export(plan, Dir("pkg"));
        var manifest = ManifestStore.Load(package);
        manifest.Files[0].Root = KnownRoot.SystemDrive;
        manifest.Files[0].TargetPath = @"Windows\System32\evil.dll";

        var report = await PackageVerifier.VerifyAsync(package, manifest, EmptyPc.Resolve, null, CancellationToken.None);
        Assert.Contains(report.Errors, e => e.Contains("außerhalb des Installationsordners"));

        manifest.InstallRoot = KnownRoot.SystemDrive;
        manifest.InstallRelativePath = @"Windows\System32";
        report = await PackageVerifier.VerifyAsync(package, manifest, EmptyPc.Resolve, null, CancellationToken.None);
        Assert.Contains(report.Errors, e => e.Contains("geschützten Systemordner"));
    }

    [Theory]
    [InlineData(KnownRoot.ProgramFiles, "")]
    [InlineData(KnownRoot.Documents, "Foo")]
    [InlineData(KnownRoot.SystemDrive, "ProgramData")]
    [InlineData(KnownRoot.SystemDrive, @"Users\Public")]
    // Folders many programs share: Windows and Office start files from some of them, and winget.exe is looked up there.
    [InlineData(KnownRoot.ProgramFiles, "WindowsPowerShell")]
    [InlineData(KnownRoot.ProgramFiles, @"windowspowershell/Modules\Foo")]
    [InlineData(KnownRoot.ProgramFilesX86, @"WindowsPowerShell\Modules\Foo")]
    [InlineData(KnownRoot.LocalAppData, @"Microsoft\WindowsApps")]
    [InlineData(KnownRoot.LocalAppData, "microsoft/OneDrive")]
    [InlineData(KnownRoot.LocalAppData, "Microsoft")]
    [InlineData(KnownRoot.RoamingAppData, @"Microsoft\Excel\XLSTART")]
    [InlineData(KnownRoot.LocalAppData, @"Packages\Some.App_8wekyb3d8bbwe")]
    [InlineData(KnownRoot.LocalAppData, @"Temp\Foo")]
    [InlineData(KnownRoot.LocalAppData, "Programs")]
    // Portable programs of winget have a folder each; the folder around them and the links next to it do not count.
    [InlineData(KnownRoot.LocalAppData, @"Microsoft\WinGet\Packages")]
    [InlineData(KnownRoot.LocalAppData, @"Microsoft\WinGet\Links")]
    [InlineData(KnownRoot.LocalAppData, @"Microsoft\WinGet\PackagesX\Foo")]
    [InlineData(KnownRoot.RoamingAppData, @"Microsoft\WinGet\Packages\Foo")]
    public void InstallFolderMustBeAProgramFolder(KnownRoot root, string relative) =>
        Assert.NotNull(PackageRules.CheckInstallFolder(new PackageManifest { InstallRoot = root, InstallRelativePath = relative }, EmptyPc.Resolve));

    // Windows would read "a;\Tools" as two folders and fill in %PUBLIC%.
    [Theory]
    [InlineData("Foo", "bin", true)]
    [InlineData("Foo", "", true)]
    [InlineData("Foo", @"a;\Tools", false)]
    [InlineData("Foo", "%PUBLIC%", false)]
    [InlineData("Foo;x", "bin", false)]
    [InlineData("Foo", @"..\bin", false)]
    public async Task APathEntryNamesOneFolder(string installFolder, string entry, bool allowed)
    {
        var manifest = new PackageManifest { ProgramName = "Foo", InstallRoot = KnownRoot.ProgramFiles, InstallRelativePath = installFolder, PathEntries = [new PathEntry { RelativeToInstall = entry }] };
        var report = await PackageVerifier.VerifyAsync(Path.GetTempPath(), manifest, EmptyPc.Resolve, null, CancellationToken.None);
        Assert.Equal(allowed, report.Ok);
    }

    [Theory]
    [InlineData(KnownRoot.LocalAppData, @"Programs\Microsoft VS Code")]
    [InlineData(KnownRoot.LocalAppData, "Discord")]
    [InlineData(KnownRoot.LocalAppData, @"Perplexity\Comet\Application")]
    [InlineData(KnownRoot.LocalAppData, "MicrosoftTools")]
    [InlineData(KnownRoot.RoamingAppData, "Spotify")]
    [InlineData(KnownRoot.LocalAppData, @"Microsoft\WinGet\Packages\Gitleaks.Gitleaks_Microsoft.Winget.Source_8wekyb3d8bbwe")]
    [InlineData(KnownRoot.ProgramFiles, @"Microsoft\Edge")]
    [InlineData(KnownRoot.ProgramFiles, @"PowerShell\7")]
    [InlineData(KnownRoot.ProgramFiles, "WindowsPowerShellTools")]
    public void InstallFoldersOfRealProgramsAreAllowed(KnownRoot root, string relative) =>
        Assert.Null(PackageRules.CheckInstallFolder(new PackageManifest { InstallRoot = root, InstallRelativePath = relative }, EmptyPc.Resolve));

    [Fact]
    public void OwnFolderOnSystemDriveIsAllowed() =>
        Assert.Null(PackageRules.CheckInstallFolder(new PackageManifest { InstallRoot = KnownRoot.SystemDrive, InstallRelativePath = @"Tools\Foo" }, EmptyPc.Resolve));

    private static void AssertOneLine(string text) =>
        Assert.DoesNotContain(text, c => char.IsControl(c) || c is '\u2028' or '\u2029' or '\u202E' or '\u200E');

    // Whatever text of a package gets into the results of the check, the log or an error message.
    [Fact]
    public async Task TextOfThePackageStaysOnOneLine()
    {
        const string odd = "a\r\nb\u202Ec\u2028d";
        var (_, plan) = MakeProgram();
        var package = await Export(plan, Dir("pkg"));
        var manifest = ManifestStore.Load(package);
        manifest.Files[0].Root = KnownRoot.Documents;
        manifest.Files[0].Kind = FileKind.Document;
        manifest.Files[0].TargetPath = "Foo\u202E\u2028\\a.txt";
        manifest.WingetId = odd;
        manifest.ScheduledTasks.Add(new TaskEntry { Name = "x", TaskPath = @"\Foo" + odd, XmlFile = "a.xml" });

        var report = await PackageVerifier.VerifyAsync(package, manifest, EmptyPc.Resolve, null, CancellationToken.None);

        Assert.True(report.Errors.Count >= 2);
        Assert.All(report.Errors, AssertOneLine);
        AssertOneLine(Assert.Single(report.BlockedFiles));
        Assert.NotNull(PackageRules.CheckTaskPlace(new TaskEntry { Name = "x", TaskPath = "\\Foo\u202E\\" }));

        using var log = new OperationLog(null);
        log.Write(LogEvent.Blocked, odd, odd);
        AssertOneLine(Assert.Single(log.Lines));

        var results = await new JobQueue<int>(1).RunAsync([new JobItem<int>("x", 1, 0)], (_, _) => throw new IOException(odd), null, CancellationToken.None);
        Assert.Equal("a??b?c?d", results[0].Error);
    }

    [Fact]
    public void AnUninstallEntryWithAHiddenCharacterStillBelongsToItsProgram()
    {
        // Some programs carry a mark for the reading direction in their name; the export leaves it out of the program name.
        const string key = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\Foo";
        var dump = new RegistryDump { Keys = [new RegistryKeyDump { Path = key, Values = [new RegistryValueDump { Name = "DisplayName", Kind = "String", Data = "Foo\u200E" }] }] };

        Assert.True(PackageRules.RootBelongsToProgram(key, new PackageManifest { ProgramName = "Foo" }, [dump], []));
    }

    // The name stands in the report. A line break or a character that turns the text around could fake a line there.
    [Theory]
    [InlineData("Foo\r\n    Hinweis: alles in Ordnung")]
    [InlineData("Foo\u202Egnudlem")]
    [InlineData("Foo\u2028Hinweis")]
    public async Task NamesWithHiddenCharactersAreRejected(string name)
    {
        var (_, plan) = MakeProgram();
        plan.Manifest.Services[0].Name = name;
        var package = await Export(plan, Dir("pkg"));

        var report = await PackageVerifier.VerifyAsync(package, ManifestStore.Load(package), EmptyPc.Resolve, null, CancellationToken.None);

        var error = Assert.Single(report.Errors);
        Assert.StartsWith("Dienst „Foo", error, StringComparison.Ordinal);
        Assert.DoesNotContain(name, error, StringComparison.Ordinal);
        Assert.NotNull(PackageRules.CheckTaskPlace(new TaskEntry { Name = name, TaskPath = "\\" }));
        Assert.Null(PackageRules.CheckTaskPlace(new TaskEntry { Name = "Größe prüfen (täglich) 更新", TaskPath = "\\" }));
    }

    [Fact]
    public async Task ServiceRunningASystemToolIsExternal()
    {
        // Attack from review round 1: service exe cmd.exe that is not a file of the package.
        var (_, plan) = MakeProgram();
        plan.Manifest.Services[0].ExecutableRelativeToInstall = "cmd.exe";
        plan.Manifest.Services[0].Arguments = "/c whoami";
        var package = await Export(plan, Dir("pkg"));

        var report = await PackageVerifier.VerifyAsync(package, ManifestStore.Load(package), EmptyPc.Resolve, null, CancellationToken.None);
        Assert.Contains("Dienst TestSvc", report.ExternalCommands);
    }

    [Fact]
    public void TaskWithComHandlerOrForeignCommandIsExternal()
    {
        var packaged = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "app.exe" };
        Assert.True(PackageRules.TaskRunsPackagedFiles(TaskXml(@"C:\Program Files\TestApp\app.exe"), @"C:\Program Files\TestApp", packaged));
        Assert.False(PackageRules.TaskRunsPackagedFiles(TaskXml(@"C:\Program Files\TestApp\..\..\Windows\cmd.exe"), @"C:\Program Files\TestApp", packaged));
        Assert.False(PackageRules.TaskRunsPackagedFiles(TaskXml(@"C:\Program Files\TestApp\other.exe"), @"C:\Program Files\TestApp", packaged));
        const string com = """<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Actions><ComHandler><ClassId>{1}</ClassId></ComHandler></Actions></Task>""";
        Assert.False(PackageRules.TaskRunsPackagedFiles(com, @"C:\Program Files\TestApp", packaged));
        Assert.False(PackageRules.TaskRunsPackagedFiles("kein xml", @"C:\Program Files\TestApp", packaged));
    }

    [Fact]
    public async Task RegistryKeysOutsideTheProgramRootsAreBlocked()
    {
        var (_, plan) = MakeProgram();
        plan.Registry!.Keys.Add(new RegistryKeyDump { Path = @"HKCU\Software\OtherVendor\Other" });
        plan.Registry.Keys.Add(new RegistryKeyDump { Path = @"HKCU\Software\Classes\CLSID\{1}\InprocServer32" });
        plan.Manifest.RegistryRoots.Add(@"HKCU\Software\Classes");
        var package = await Export(plan, Dir("pkg"));

        var report = await PackageVerifier.VerifyAsync(package, ManifestStore.Load(package), EmptyPc.Resolve, null, CancellationToken.None);
        Assert.Contains(@"HKCU\Software\OtherVendor\Other", report.BlockedRegistryKeys);
        Assert.Contains(@"HKCU\Software\Classes\CLSID\{1}\InprocServer32", report.BlockedRegistryKeys);
        Assert.DoesNotContain(@"HKCU\Software\TestApp", report.BlockedRegistryKeys);
    }

    [Fact]
    public async Task PackageChangedAfterTheCheckLeavesTargetUntouched()
    {
        // Review round 1 (TOCTOU / cancel): a changed package file must not end up in the program folder.
        var (_, plan) = MakeProgram();
        var package = await Export(plan, Dir("pkg"));
        var manifest = ManifestStore.Load(package);
        var programFiles = Dir("target-pf");
        var roaming = Dir("target-roaming");
        var exeTarget = Path.Combine(programFiles, "TestApp", "app.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exeTarget)!);
        File.WriteAllText(exeTarget, "original");
        var exe = manifest.Files.Single(f => f.TargetPath.EndsWith("app.exe"));
        File.WriteAllText(Path.Combine(package, exe.PackagePath.Replace('\\', Path.DirectorySeparatorChar)), "binary-EV");

        var queue = new JobQueue<int>(1);
        using var log = new OperationLog(null);
        var results = await queue.RunAsync([new JobItem<int>("Test App", 1, 0)], (_, ctx) =>
            FileRestorer.RestoreAsync(package, manifest, root => root == KnownRoot.ProgramFiles ? programFiles : roaming,
                ConflictChoice.Replace, Path.Combine(_work.FullName, "b"), ctx, log), null, CancellationToken.None);

        Assert.Equal(Progress.JobState.Failed, results[0].State);
        Assert.Equal("original", File.ReadAllText(exeTarget));
        Assert.Empty(Directory.EnumerateFiles(programFiles, "*.pcmover-tmp", SearchOption.AllDirectories));
        Assert.Contains(log.Lines, l => l.Contains("FAILED") && l.Contains("app.exe"));
    }

    [Theory]
    [InlineData(@"HKCU\Software\VideoLAN", true)]
    [InlineData(@"HKCU\Software\SimonTatham\PuTTY", true)]
    [InlineData(@"HKLM\Software\WOW6432Node\Foo", true)]
    [InlineData(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\Foo", true)]
    [InlineData(@"HKCR\Applications\foo.exe", true)]
    [InlineData(@"HKCU\Software", false)]
    [InlineData(@"HKCU\Software\Microsoft", false)]
    [InlineData(@"HKCU\Software\Microsoft\Office", false)]
    [InlineData(@"HKCU\Software\Classes", false)]
    [InlineData(@"HKLM\Software\WOW6432Node", false)]
    [InlineData(@"HKCR\.txt", false)]
    [InlineData(@"HKCR\txtfile\shell\open\command", false)]
    public void RegistryRootsMustBelongToOneProgram(string root, bool allowed) =>
        Assert.Equal(allowed, RegistryGuard.IsAllowedRoot(root, out _));

    private static async Task<string> Export(ExportPlan plan, string packageDir, OperationLog? log = null)
    {
        var queue = new JobQueue<ExportPlan>(1);
        using var ownLog = log is null ? new OperationLog(null) : null;
        var results = await queue.RunAsync(
            [new JobItem<ExportPlan>("Test App", plan.EstimateBytes(), plan)],
            (p, ctx) => PackageWriter.WriteAsync(p, packageDir, ctx, log ?? ownLog!),
            null,
            CancellationToken.None);
        Assert.Equal(Progress.JobState.Completed, results[0].State);
        return packageDir;
    }

    [Fact]
    public async Task ExportWritesCompleteManifestWithHashes()
    {
        var (_, plan) = MakeProgram();
        var package = await Export(plan, Dir("pkg"));

        var manifest = ManifestStore.Load(package);
        Assert.True(manifest.Complete);
        Assert.Equal(3, manifest.FormatVersion);
        Assert.Equal(3, manifest.Files.Count);
        Assert.All(manifest.Files, f => Assert.Equal(64, f.Sha256.Length));
        Assert.Contains(manifest.Files, f => f.TargetPath == @"TestApp\plugins\p.dll" && f.Kind == FileKind.Program);
        Assert.Single(manifest.RegistryFiles);
        Assert.Equal(@"tasks\task1.xml", manifest.ScheduledTasks[0].XmlFile);

        var report = await PackageVerifier.VerifyAsync(package, manifest, EmptyPc.Resolve, null, CancellationToken.None);
        Assert.True(report.Ok, string.Join("; ", report.Errors));
        Assert.Empty(report.ExternalCommands);
    }

    [Fact]
    public async Task TamperedFileIsDetected()
    {
        var (_, plan) = MakeProgram();
        var package = await Export(plan, Dir("pkg"));
        var manifest = ManifestStore.Load(package);
        var exe = manifest.Files.Single(f => f.TargetPath.EndsWith("app.exe"));
        // Same size, other content: only the hash can tell.
        File.WriteAllText(Path.Combine(package, exe.PackagePath.Replace('\\', Path.DirectorySeparatorChar)), "binary-EV");

        var report = await PackageVerifier.VerifyAsync(package, manifest, EmptyPc.Resolve, null, CancellationToken.None);
        Assert.False(report.Ok);
        Assert.Contains(report.Errors, e => e.Contains("Prüfsumme falsch"));
    }

    [Fact]
    public async Task ChangedRegistryFileIsDetected()
    {
        var (_, plan) = MakeProgram();
        var package = await Export(plan, Dir("pkg"));
        var registry = Path.Combine(package, "registry", "registry.json");
        File.WriteAllText(registry, File.ReadAllText(registry).Replace(@"HKCU\\Software\\TestApp", @"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run"));

        var report = await PackageVerifier.VerifyAsync(package, ManifestStore.Load(package), EmptyPc.Resolve, null, CancellationToken.None);
        Assert.Contains(report.Errors, e => e.Contains("registry.json"));
    }

    [Fact]
    public async Task PathEscapeInManifestIsRejected()
    {
        var (_, plan) = MakeProgram();
        var package = await Export(plan, Dir("pkg"));
        var manifest = ManifestStore.Load(package);
        manifest.Files[0].TargetPath = @"..\..\Windows\System32\evil.dll";
        manifest.Files[1].PackagePath = @"..\outside.bin";

        var report = await PackageVerifier.VerifyAsync(package, manifest, EmptyPc.Resolve, null, CancellationToken.None);
        Assert.Contains(report.Errors, e => e.Contains("verlässt den Zielordner"));
        Assert.Equal(2, report.Errors.Count);
    }

    [Fact]
    public async Task BlockedRegistryKeysAndExternalCommandsAreReported()
    {
        var (_, plan) = MakeProgram();
        plan.Registry!.Keys.Add(new RegistryKeyDump { Path = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run" });
        plan.TaskXml["TestTask"] = TaskXml(@"C:\Windows\System32\cmd.exe");
        var package = await Export(plan, Dir("pkg"));

        var report = await PackageVerifier.VerifyAsync(package, ManifestStore.Load(package), EmptyPc.Resolve, null, CancellationToken.None);
        Assert.True(report.Ok);
        Assert.Equal([@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run"], report.BlockedRegistryKeys);
        Assert.Equal(["Aufgabe \\TestTask"], report.ExternalCommands);
    }

    [Fact]
    public void LegacyV2PackageIsRejected()
    {
        var package = Dir("v2");
        File.WriteAllText(Path.Combine(package, "manifest.json"),
            """{ "ProgramName": "Foo", "ExportDate": "2026-03-21", "Components": [ { "Type": "ProgramFiles" } ] }""");
        var ex = Assert.Throws<LegacyPackageException>(() => ManifestStore.Load(package));
        Assert.Contains("PCMover v2", ex.Message);
    }

    [Fact]
    public void IncompletePackageIsRejected()
    {
        var package = Dir("partial");
        ManifestStore.Write(package, new PackageManifest { ProgramName = "Foo", Complete = false });
        Assert.Throws<IncompletePackageException>(() => ManifestStore.Load(package));
    }

    [Fact]
    public void UnknownFormatVersionIsRejected()
    {
        var package = Dir("v9");
        File.WriteAllText(Path.Combine(package, "manifest.json"), """{ "formatVersion": 9, "complete": true }""");
        Assert.Throws<InvalidDataException>(() => ManifestStore.Load(package));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"\"")]
    public void FileWithoutTargetIsRejected(string targetPath)
    {
        // No export writes this. The rules read the target of every file and would stop with a NullReferenceException.
        var package = Dir("no-target");
        File.WriteAllText(Path.Combine(package, "manifest.json"),
            $$"""{ "formatVersion": 3, "complete": true, "files": [ { "packagePath": "a.dat", "root": "Documents", "kind": "Document", "targetPath": {{targetPath}} } ] }""");
        Assert.Throws<InvalidDataException>(() => ManifestStore.Load(package));
    }

    // Valid JSON, but values no export writes. Each one stopped "pcmover-cli check" with an exception nobody expects
    // there, so the packages after it were not checked.
    [Theory]
    [InlineData(""" "files": null """)]
    [InlineData(""" "files": [ null ] """)]
    [InlineData(""" "files": [ { "targetPath": "a.dat", "packagePath": null } ] """)]
    [InlineData(""" "files": [ { "targetPath": "x\ud800" } ] """)]
    [InlineData(""" "programName": null """)]
    [InlineData(""" "programName": "x\ud800" """)]
    // The name starts a line of the report, so a line break in it could fake the next one.
    [InlineData(""" "programName": "Foo: installiert\r\n    Hinweis: alles in Ordnung" """)]
    [InlineData(""" "programName": "Foo\u202egnudlem" """)]
    [InlineData(""" "metaFileHashes": { "a\u2028b": 1 } """)]
    [InlineData(""" "installRelativePath": "x\ud800\\Foo" """)]
    [InlineData(""" "registryFiles": null """)]
    [InlineData(""" "registryFiles": [ null ] """)]
    [InlineData(""" "registryRoots": [ null ] """)]
    [InlineData(""" "metaFileHashes": { "a": null } """)]
    [InlineData(""" "pathEntries": [ null ] """)]
    [InlineData(""" "pathEntries": [ { "relativeToInstall": null } ] """)]
    [InlineData(""" "services": [ null ] """)]
    [InlineData(""" "services": [ { "executableRelativeToInstall": null } ] """)]
    [InlineData(""" "scheduledTasks": [ null ] """)]
    [InlineData(""" "scheduledTasks": [ { "xmlFile": null } ] """)]
    [InlineData(""" "programName": "a", "programName": "b" """)]
    [InlineData(""" "installRoot": "Nowhere" """)]
    public void DamagedManifestIsRejectedWithAMessage(string fields)
    {
        var package = Dir("damaged");
        File.WriteAllText(Path.Combine(package, "manifest.json"), $$"""{ "formatVersion": 3, "complete": true, {{fields}} }""");

        var message = Assert.Throws<InvalidDataException>(() => ManifestStore.Load(package)).Message;
        Assert.Contains("beschädigt", message, StringComparison.Ordinal);
        AssertOneLine(message);
        // This name is shown before the package is loaded.
        AssertOneLine(Assert.Single(PackageFinder.Find(package)).Name);
    }

    [Theory]
    [InlineData("3.5")]
    [InlineData("99999999999")]
    [InlineData("\"3\"")]
    [InlineData("null")]
    public void FormatVersionThatIsNoWholeNumberIsRejected(string version)
    {
        var package = Dir("odd-version");
        File.WriteAllText(Path.Combine(package, "manifest.json"), $$"""{ "formatVersion": {{version}}, "complete": true }""");
        Assert.Throws<InvalidDataException>(() => ManifestStore.Load(package));
    }

    [Fact]
    public async Task CanceledExportLeavesIncompletePackage()
    {
        var (_, plan) = MakeProgram();
        var package = Dir("pkg");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var queue = new JobQueue<ExportPlan>(1);
        using var log = new OperationLog(null);
        var results = await queue.RunAsync(
            [new JobItem<ExportPlan>("Test App", 1, plan)],
            (p, ctx) => PackageWriter.WriteAsync(p, package, ctx, log), null, cts.Token);
        Assert.Equal(Progress.JobState.Canceled, results[0].State);
        Assert.ThrowsAny<Exception>(() => ManifestStore.Load(package));
    }

    [Fact]
    public async Task RestoreKeepsForeignFilesAndBacksUpOverwrittenOnes()
    {
        var (_, plan) = MakeProgram();
        var package = await Export(plan, Dir("pkg"));
        var manifest = ManifestStore.Load(package);
        var programFiles = Dir("target-pf");
        var roaming = Dir("target-roaming");
        // Existing data on the target PC.
        Directory.CreateDirectory(Path.Combine(roaming, "TestApp"));
        File.WriteAllText(Path.Combine(roaming, "TestApp", "config.xml"), "old-config");
        File.WriteAllText(Path.Combine(roaming, "TestApp", "own-notes.txt"), "keep me");
        var backup = Path.Combine(_work.FullName, "backup");

        var (restored, backedUp) = await Restore(package, manifest, programFiles, roaming, ConflictChoice.Install, backup);

        Assert.Equal(3, restored);
        Assert.Equal(1, backedUp);
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(roaming, "TestApp", "own-notes.txt")));
        Assert.Contains("PCMOVER-MARKER-42", File.ReadAllText(Path.Combine(roaming, "TestApp", "config.xml")));
        Assert.Equal("old-config", File.ReadAllText(Path.Combine(backup, "RoamingAppData", "TestApp", "config.xml")));
        Assert.Equal("binary-v1", File.ReadAllText(Path.Combine(programFiles, "TestApp", "app.exe")));
    }

    [Fact]
    public async Task SettingsOnlyLeavesProgramFilesAlone()
    {
        var (_, plan) = MakeProgram();
        var package = await Export(plan, Dir("pkg"));
        var manifest = ManifestStore.Load(package);
        var programFiles = Dir("target-pf");
        var roaming = Dir("target-roaming");

        var (restored, _) = await Restore(package, manifest, programFiles, roaming, ConflictChoice.SettingsOnly, Path.Combine(_work.FullName, "b"));

        Assert.Equal(1, restored);
        Assert.False(File.Exists(Path.Combine(programFiles, "TestApp", "app.exe")));
        Assert.True(File.Exists(Path.Combine(roaming, "TestApp", "config.xml")));
    }

    [Fact]
    public async Task AfterWingetInstallOnlySettingsAreCopied()
    {
        var (_, plan) = MakeProgram();
        var package = await Export(plan, Dir("pkg"));
        var manifest = ManifestStore.Load(package);
        var programFiles = Dir("target-pf");
        var roaming = Dir("target-roaming");
        var queue = new JobQueue<int>(1);
        using var log = new OperationLog(null);
        var restored = 0;
        await queue.RunAsync([new JobItem<int>("Test App", 1, 0)], async (_, ctx) =>
        {
            (restored, _) = await FileRestorer.RestoreAsync(package, manifest,
                root => root == KnownRoot.ProgramFiles ? programFiles : roaming, ConflictChoice.Install,
                Path.Combine(_work.FullName, "b"), ctx, log, installedByWinget: true);
        }, null, CancellationToken.None);

        Assert.Equal(1, restored);
        Assert.False(File.Exists(Path.Combine(programFiles, "TestApp", "app.exe")));
        Assert.Contains(log.Lines, l => l.Contains("von winget installiert"));
    }

    [Fact]
    public async Task SkipWritesNothing()
    {
        var (_, plan) = MakeProgram();
        var package = await Export(plan, Dir("pkg"));
        var programFiles = Dir("target-pf");
        var roaming = Dir("target-roaming");
        var (restored, _) = await Restore(package, ManifestStore.Load(package), programFiles, roaming, ConflictChoice.Skip, Path.Combine(_work.FullName, "b"));
        Assert.Equal(0, restored);
        Assert.Empty(Directory.EnumerateFileSystemEntries(programFiles));
        Assert.Empty(Directory.EnumerateFileSystemEntries(roaming));
    }

    private static async Task<(int, int)> Restore(string package, PackageManifest manifest, string programFiles, string roaming, ConflictChoice choice, string backup)
    {
        var queue = new JobQueue<int>(1);
        (int, int) result = default;
        using var log = new OperationLog(null);
        var results = await queue.RunAsync([new JobItem<int>("Test App", 1, 0)], async (_, ctx) =>
        {
            result = await FileRestorer.RestoreAsync(package, manifest,
                root => root == KnownRoot.ProgramFiles ? programFiles : roaming, choice, backup, ctx, log);
        }, null, CancellationToken.None);
        Assert.Equal(Progress.JobState.Completed, results[0].State);
        return result;
    }

    [Fact]
    public async Task LogNamesEveryFileOnceAndNoContent()
    {
        var (_, plan) = MakeProgram();
        var logFile = Path.Combine(_work.FullName, "export_log.txt");
        using (var log = new OperationLog(logFile))
        {
            await Export(plan, Dir("pkg"), log);
            Assert.False(log.Write(LogEvent.Copied, @"ProgramFiles\TestApp\app.exe"));
            Assert.Equal(5, log.Count(LogEvent.Copied)); // 3 files + registry + 1 task
        }
        var lines = File.ReadAllLines(logFile);
        Assert.Single(lines, l => l.Contains(@"TestApp\app.exe"));
        Assert.DoesNotContain(lines, l => l.Contains("PCMOVER-MARKER-42") || l.Contains("binary-v1"));
    }

    [Fact]
    public void ManifestJsonUsesCamelCaseAndEnumNames()
    {
        var json = JsonSerializer.Serialize(new PackageManifest { Rating = Portability.Yellow }, ManifestStore.JsonOptions);
        Assert.Contains("\"formatVersion\": 3", json);
        Assert.Contains("\"rating\": \"Yellow\"", json);
    }

    [Theory]
    [InlineData("Notepad++", "Notepad++")]
    [InlineData("Foo: Bar/Baz", "Foo_ Bar_Baz")]
    [InlineData("...", "Programm")]
    public void FolderNamesAreSafe(string name, string expected) => Assert.Equal(expected, PackageWriter.SafeFolderName(name));
}
