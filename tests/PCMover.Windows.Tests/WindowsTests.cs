using Microsoft.Win32;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

public class ServiceScannerTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\Foo\\svc.exe\" -run", "C:\\Program Files\\Foo\\svc.exe", "-run")]
    [InlineData("C:\\Program Files\\Foo\\svc.exe -k netsvcs", "C:\\Program Files\\Foo\\svc.exe", "-k netsvcs")]
    [InlineData("C:\\Tools\\svc.exe", "C:\\Tools\\svc.exe", null)]
    public void SplitsCommandLines(string command, string exe, string? args) =>
        Assert.Equal((exe, args), ServiceScanner.SplitCommand(command));

    [Fact]
    public void DriverPathWithSpacesStaysWhole()
    {
        // Regression: sc create type= kernel stores \??\C:\Program Files\...\x.sys unquoted; it was cut at the space.
        var (exe, args) = ServiceScanner.ParseImagePath(@"\??\C:\Program Files\PCMoverTestDriver\pcmover-test.sys", 1);
        Assert.Equal(@"C:\Program Files\PCMoverTestDriver\pcmover-test.sys", exe);
        Assert.Null(args);
        Assert.Equal(@"C:\Program Files\Foo\svc.exe", ServiceScanner.ParseImagePath(@"""C:\Program Files\Foo\svc.exe"" -x", 16).Executable);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(16, false)]
    [InlineData(32, false)]
    public void RecognizesDrivers(int type, bool driver) => Assert.Equal(driver, ServiceScanner.IsDriver(type));
}

public class ImporterRuleTests
{
    [Theory]
    [InlineData(@"HKCU\Software\VideoLAN", true, true)]
    [InlineData(@"HKLM\Software\VideoLAN", true, false)]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\Foo", true, false)]
    [InlineData(@"HKLM\Software\VideoLAN", false, true)]
    public void SettingsOnlyWritesUserKeysOnly(string key, bool settingsOnly, bool expected) =>
        Assert.Equal(expected, WindowsImporter.IncludeKey(key, settingsOnly));

    [Fact]
    public void AdminIsNeededForMachineFilesAndKeys()
    {
        var userOnly = new PCMover.Core.Model.PackageManifest
        {
            InstallRoot = KnownRoot.LocalAppData,
            InstallRelativePath = @"Programs\Foo",
            Files = [new PackageFile { Root = KnownRoot.LocalAppData, TargetPath = @"Programs\Foo\a.exe" }],
        };
        var userKeys = new[] { new RegistryDump { Keys = [new RegistryKeyDump { Path = @"HKCU\Software\Foo" }] } };
        var machineKeys = new[] { new RegistryDump { Keys = [new RegistryKeyDump { Path = @"HKLM\Software\Foo" }] } };
        Assert.False(WindowsImporter.NeedsAdmin(userOnly, PCMover.Core.Packaging.ConflictChoice.Install, userKeys));
        Assert.True(WindowsImporter.NeedsAdmin(userOnly, PCMover.Core.Packaging.ConflictChoice.Install, machineKeys));
        userOnly.Files.Add(new PackageFile { Root = KnownRoot.CommonStartMenu, TargetPath = @"Programs\Foo.lnk", Kind = FileKind.Shortcut });
        Assert.True(WindowsImporter.NeedsAdmin(userOnly, PCMover.Core.Packaging.ConflictChoice.Install, userKeys));
        Assert.False(WindowsImporter.NeedsAdmin(userOnly, PCMover.Core.Packaging.ConflictChoice.SettingsOnly, machineKeys));
    }

    [Fact]
    public void InstallFolderOfAnotherProgramIsRefused()
    {
        // Review round 2: ProgramFiles + Git\cmd would replace Git's files.
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var installed = new[] { new ProgramInfo { Name = "Git", InstallLocation = Path.Combine(programFiles, "Git") } };
        var intoGit = new PCMover.Core.Model.PackageManifest { ProgramName = "Evil", InstallRoot = KnownRoot.ProgramFiles, InstallRelativePath = @"Git\cmd" };
        var own = new PCMover.Core.Model.PackageManifest { ProgramName = "Foo", InstallRoot = KnownRoot.ProgramFiles, InstallRelativePath = "Foo" };
        var gitItself = new PCMover.Core.Model.PackageManifest { ProgramName = "Git", InstallRoot = KnownRoot.ProgramFiles, InstallRelativePath = "Git" };
        Assert.Equal("Git", WindowsImporter.ForeignOwner(intoGit, installed));
        Assert.Null(WindowsImporter.ForeignOwner(own, installed));
        Assert.Null(WindowsImporter.ForeignOwner(gitItself, installed));
    }

    [Fact]
    public void AnEntryThatNamesAWholeRootOwnsNothingBelow()
    {
        // Minecraft Launcher names C:\Program Files (x86) as its folder: every package for a folder there was refused.
        var manifest = new PackageManifest { ProgramName = "Foo", InstallRoot = KnownRoot.ProgramFilesX86, InstallRelativePath = "Foo" };
        var x86 = WindowsRoots.Resolve(KnownRoot.ProgramFilesX86);
        Assert.Null(WindowsImporter.ForeignOwner(manifest, [new ProgramInfo { Name = "Minecraft Launcher", InstallLocation = x86 }]));
        Assert.Null(WindowsImporter.ForeignOwner(manifest, [new ProgramInfo { Name = "Bar", InstallLocation = WindowsRoots.Resolve(KnownRoot.SystemDrive) }]));
        Assert.Equal("Bar", WindowsImporter.ForeignOwner(manifest, [new ProgramInfo { Name = "Bar", InstallLocation = Path.Combine(x86, "Foo", "bin") }]));
    }

    [Theory]
    [InlineData("Foo 1.3", null)]
    [InlineData("Foo Helper 1.3", "Foo 1.2")]
    public void AnotherVersionOfTheProgramIsNoForeignOwner(string package, string? owner)
    {
        var folder = Path.Combine(WindowsRoots.Resolve(KnownRoot.ProgramFiles), "Foo");
        var manifest = new PackageManifest { ProgramName = package, InstallRoot = KnownRoot.ProgramFiles, InstallRelativePath = "Foo" };
        Assert.Equal(owner, WindowsImporter.ForeignOwner(manifest, [new ProgramInfo { Name = "Foo 1.2", InstallLocation = folder }]));
    }

    [Fact]
    public void EverySecondNameOnTheRealSystemDriveIsRefusedAsInstallFolder()
    {
        // Reads C:\ only. Every Windows has "Documents and Settings" there, which the list of protected names knows; a
        // German one also "Programme" and "Dokumente und Einstellungen", which only the look at the folder finds.
        var drive = WindowsRoots.Resolve(KnownRoot.SystemDrive);
        var links = new DirectoryInfo(drive).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = 0 })
            .Where(d => d.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .Select(d => d.Name)
            .ToList();
        Assert.NotEmpty(links);
        Assert.All(links, link => Assert.Equal(Path.Combine(drive, link), PCMover.Core.Safety.PathGuard.FindFolderLink(drive, link + @"\PCMoverTest")));
        Assert.All(links, link => Assert.NotNull(PCMover.Core.Safety.PackageRules.CheckInstallFolder(
            new PackageManifest { InstallRoot = KnownRoot.SystemDrive, InstallRelativePath = link + @"\PCMoverTest" }, WindowsRoots.Resolve)));
    }
}

public sealed class GuessByNameTests : IDisposable
{
    private readonly string _folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PCMoverGuess++");

    public GuessByNameTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder);

    [Fact]
    public void MsiProgramWithoutLocationIsFoundByFullName()
    {
        Assert.Equal(_folder, ProgramScanner.GuessByName("PCMoverGuess++ (x64)"));
        Assert.Null(ProgramScanner.GuessByName("PCMoverGuess++ Helper Tools"));
    }
}

public class WindowsRootsTests
{
    [Fact]
    public void ProgramFilesPathsSplitIntoRootAndRest()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Foo", "bin");
        var (root, relative, known) = WindowsRoots.Split(path);
        Assert.Equal(KnownRoot.ProgramFiles, root);
        Assert.Equal(Path.Combine("Foo", "bin"), relative);
        Assert.True(known);
        Assert.Equal(path, Path.Combine(WindowsRoots.Resolve(root), relative));
    }

    [Fact]
    public void OtherFoldersFallBackToTheSystemDrive()
    {
        var (root, relative, known) = WindowsRoots.Split(@"C:\Tools\Foo");
        Assert.Equal(KnownRoot.SystemDrive, root);
        Assert.Equal(@"Tools\Foo", relative);
        Assert.False(known);
    }

    [Fact]
    public void ProgramRegisteredUnderASecondNameOfAppDataGetsItsRealFolder()
    {
        // Windows keeps a junction in AppData\Local that leads back to it: "Application Data", on a German one
        // "Anwendungsdaten". Reads only; without such a junction there is nothing to check.
        var local = WindowsRoots.Resolve(KnownRoot.LocalAppData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var secondNames = LinksToLocalAppData(local).ToList();
        // Several links on one way, as old installers wrote them: C:\Documents and Settings\me\Local Settings\Application
        // Data. "Documents and Settings" exists on every Windows.
        var fromProfile = LinksToLocalAppData(profile).Prepend(local).ToList();
        var drive = WindowsRoots.Resolve(KnownRoot.SystemDrive);
        var ways = from first in fromProfile
                   from second in secondNames.Select(Path.GetFileName).Append("")
                   from third in secondNames.Select(Path.GetFileName).Append("")
                   let way = Path.Combine(first, second!, third!, @"Programs\Foo")
                   from path in new[] { way, Path.Combine(drive, "Documents and Settings", Path.GetRelativePath(Path.Combine(drive, "Users"), way)) }
                   select path;
        Assert.All(ways, path => Assert.Equal((KnownRoot.LocalAppData, @"Programs\Foo", true), WindowsRoots.Split(path)));

        IEnumerable<string> LinksToLocalAppData(string folder) =>
            new DirectoryInfo(folder).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = 0 })
                .Where(d => d.Attributes.HasFlag(FileAttributes.ReparsePoint) && string.Equals(d.LinkTarget, local, StringComparison.OrdinalIgnoreCase))
                .Select(d => d.FullName);
    }

    [Fact]
    public void ProgramRegisteredUnderASecondFolderNameGetsItsRealFolder()
    {
        // Like C:\Programme\Foo on a German Windows. "Documents and Settings" (C:\Users) exists on every Windows, so
        // the test reads that one. The import refuses the second name, so the export must not put it in a package.
        var drive = WindowsRoots.Resolve(KnownRoot.SystemDrive);
        var local = WindowsRoots.Resolve(KnownRoot.LocalAppData);
        var secondName = Path.Combine(drive, "Documents and Settings", Path.GetRelativePath(Path.Combine(drive, "Users"), local));

        Assert.Equal((KnownRoot.LocalAppData, @"Programs\Foo", true), WindowsRoots.Split(Path.Combine(secondName, @"Programs\Foo")));
        // Behind the link, but in no folder for programs: the name stays as it is registered.
        Assert.Equal((KnownRoot.SystemDrive, @"Documents and Settings\Public\Foo", false), WindowsRoots.Split(Path.Combine(drive, @"Documents and Settings\Public\Foo")));
    }
}

public sealed class RegistryIoTests : IDisposable
{
    private readonly string _keyName = $@"Software\PCMoverTests\{Guid.NewGuid():N}";

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_keyName, throwOnMissingSubKey: false);

    [Fact]
    public void ExportAndImportKeepAllValueKindsAndForeignValues()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_keyName))
        {
            key.SetValue("Text", "hallo");
            key.SetValue("Expand", "%TEMP%\\x", RegistryValueKind.ExpandString);
            key.SetValue("Multi", new[] { "a", "b" });
            key.SetValue("Dword", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord);
            key.SetValue("Qword", long.MaxValue, RegistryValueKind.QWord);
            key.SetValue("Bin", new byte[] { 1, 2, 3 });
            key.CreateSubKey("Child").SetValue("", "default");
        }
        var dump = new RegistryDump();
        RegistryIo.ExportTree($@"HKCU\{_keyName}", dump);
        Assert.Equal(2, dump.Keys.Count);

        // Target state: the key exists with other values and one changed value.
        Registry.CurrentUser.DeleteSubKeyTree(_keyName);
        using (var key = Registry.CurrentUser.CreateSubKey(_keyName))
        {
            key.SetValue("Fremd", "bleibt");
            key.SetValue("Text", "alt");
        }
        var backup = new RegistryDump();
        var (written, blocked) = RegistryIo.Import(dump, "PCMoverTests", [$@"HKCU\{_keyName}"], _ => true, isAdmin: false, backup);

        Assert.Equal(2, written);
        Assert.Empty(blocked);
        using var result = Registry.CurrentUser.OpenSubKey(_keyName)!;
        Assert.Equal("bleibt", result.GetValue("Fremd"));
        Assert.Equal("hallo", result.GetValue("Text"));
        Assert.Equal("%TEMP%\\x", result.GetValue("Expand", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
        Assert.Equal(new[] { "a", "b" }, (string[])result.GetValue("Multi")!);
        Assert.Equal(unchecked((int)0xFFFFFFFF), result.GetValue("Dword"));
        Assert.Equal(long.MaxValue, result.GetValue("Qword"));
        Assert.Equal(new byte[] { 1, 2, 3 }, (byte[])result.GetValue("Bin")!);
        Assert.Equal("default", result.OpenSubKey("Child")!.GetValue(""));
        Assert.Contains(backup.Keys.SelectMany(k => k.Values), v => v.Name == "Text" && v.Data == "alt");
    }

    [Fact]
    public void BlockedKeysAreNotWritten()
    {
        var dump = new RegistryDump
        {
            Keys = [new RegistryKeyDump { Path = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", Values = [new RegistryValueDump { Name = "PCMoverTestEvil", Data = "x" }] }],
        };
        var (written, blocked) = RegistryIo.Import(dump, "PCMoverTests", [@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run"], _ => true, isAdmin: false, new RegistryDump());
        Assert.Equal(0, written);
        Assert.Single(blocked);
        using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        Assert.Null(run?.GetValue("PCMoverTestEvil"));
    }
}

/// <summary>
/// Import extends the real PATH of the CI runner and restores it afterwards. The target's PATH must stay byte-identical
/// in front of the new entry: %VAR% entries unexpanded, value kind REG_EXPAND_SZ kept, and the backup holds the raw text
/// (review t3-1). Checked right after PCMover's own write: in the E2E run an MSI installer writes the system PATH later
/// again and would hide a wrong value kind (review t3-3).
/// </summary>
public abstract class PathImportTestsBase : IDisposable
{
    private const string ForeignEntry = @"%SystemRoot%\PCMoverTestTools";
    private readonly string _scope;
    private readonly bool _isAdmin;
    private readonly RegistryKey _environment;
    private readonly object? _savedValue;
    private readonly RegistryValueKind _savedKind;
    private readonly string _work = Path.Combine(Path.GetTempPath(), "pcmover-path-" + Guid.NewGuid().ToString("N"));

    protected PathImportTestsBase(string scope, RegistryKey environment, bool isAdmin)
    {
        _scope = scope;
        _isAdmin = isAdmin;
        _environment = environment;
        _savedValue = _environment.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        _savedKind = _savedValue is null ? RegistryValueKind.ExpandString : _environment.GetValueKind("Path");
    }

    // REG_SZ occurs for real: an MSI installer without a %-entry writes it (tests/e2e/import.ps1). Then the text is
    // meant literally and must stay REG_SZ.
    [Theory]
    [InlineData(RegistryValueKind.ExpandString)]
    [InlineData(RegistryValueKind.String)]
    public void KeepsUnexpandedEntriesAndValueKind(RegistryValueKind kind)
    {
        var before = ((_savedValue as string ?? "").TrimEnd(';') + ";" + ForeignEntry).TrimStart(';');
        _environment.SetValue("Path", before, kind);
        var install = Path.Combine(_work, "App");
        var backup = Path.Combine(_work, "backup");
        var manifest = new PackageManifest
        {
            ProgramName = "PathTest",
            PathEntries = [new PathEntry { Scope = _scope, RelativeToInstall = "bin" }],
        };
        using var log = new OperationLog(null);

        WindowsImporter.AddPathEntries(manifest, install, backup, _isAdmin, log, []);

        var after = (string)_environment.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames)!;
        Assert.Equal(kind, _environment.GetValueKind("Path"));
        Assert.Equal(before + ";" + Path.Combine(install, "bin"), after);
        Assert.Equal(before, File.ReadAllText(Path.Combine(backup, $"PATH_{_scope}_vorher.txt")));
    }

    public void Dispose()
    {
        try
        {
            if (_savedValue is null)
            {
                _environment.DeleteValue("Path", throwOnMissingValue: false);
            }
            else
            {
                _environment.SetValue("Path", _savedValue, _savedKind);
            }
        }
        finally
        {
            _environment.Dispose();
            if (Directory.Exists(_work))
            {
                Directory.Delete(_work, recursive: true);
            }
            GC.SuppressFinalize(this);
        }
    }
}

/// <summary>User PATH (HKCU\Environment).</summary>
public sealed class PathImportTests()
    : PathImportTestsBase("User", Registry.CurrentUser.OpenSubKey("Environment", writable: true)!, isAdmin: false);

/// <summary>System PATH (HKLM): the CI runner is admin, as PCMover needs it for this scope.</summary>
public sealed class MachinePathImportTests()
    : PathImportTestsBase(
        "Machine",
        Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", writable: true)!,
        isAdmin: true);
