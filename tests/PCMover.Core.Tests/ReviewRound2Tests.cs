using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Safety;

namespace PCMover.Core.Tests;

/// <summary>
/// Regression tests for review round 2 (class: the check reads text differently than Windows/.NET when writing).
/// Each probe of review-2.md plus the neighbouring inputs of the same class.
/// </summary>
public sealed class ReviewRound2Tests : IDisposable
{
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("pcmover-r2-");

    public void Dispose()
    {
        try
        {
            _work.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Temp folder.
        }
    }

    // Probe 3 and neighbours: Windows strips trailing dots/spaces, resolves 8.3 names and device names.
    [Theory]
    [InlineData(@"Windows.\System32")]
    [InlineData(@"Windows .\System32")]
    [InlineData(@"WINDOW~1\System32")]
    [InlineData(@"PROGRA~3\evil")]
    [InlineData(@"Foo \bar.dll")]
    [InlineData(@"Foo\\bar.dll")]
    [InlineData("Foo//bar.dll")]
    [InlineData(@"Foo\.\bar.dll")]
    [InlineData(@"CON\bar.dll")]
    [InlineData(@"Foo\nul.txt")]
    [InlineData(@"Foo\COM1")]
    [InlineData(@"Foo\")]
    public void PathsWindowsWouldReinterpretAreRejected(string path) =>
        Assert.False(PathGuard.IsSafeRelative(path, out _), path);

    [Theory]
    [InlineData(@"Windows.\System32")]
    [InlineData(@"windows\system32")]
    [InlineData(@"WINDOW~1\System32")]
    [InlineData(@"ProgramData.\Foo")]
    public void SystemFoldersOnTheSystemDriveStayProtected(string relative) =>
        Assert.NotNull(PackageRules.CheckInstallFolder(new PackageManifest { InstallRoot = KnownRoot.SystemDrive, InstallRelativePath = relative }, EmptyPc.Resolve));

    // Probe 1 and neighbours: .NET CreateSubKey drops empty key parts, so "\\" must not slip past the block list.
    [Theory]
    [InlineData(@"HKCU\Software\\Microsoft\Windows\CurrentVersion\Run")]
    [InlineData(@"HKLM\Software\\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\sethc.exe")]
    [InlineData(@"HKCU\\Software\Microsoft\Windows\CurrentVersion\Run")]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run\")]
    [InlineData(@"HKCU\Software\ Microsoft\Windows\CurrentVersion\Run")]
    public void EmptyOrPaddedKeyPartsAreBlocked(string key) =>
        Assert.False(RegistryGuard.IsAllowed(key, [key], out _), key);

    // Probe 4 (HKCR part): shell handlers under HKCR\Applications\<exe> would hijack "open with".
    [Theory]
    [InlineData(@"HKCR\Applications\notepad.exe\shell\open\command")]
    [InlineData(@"HKCR\Applications\foo.exe\shellex\ContextMenuHandlers\x")]
    [InlineData(@"HKCR\Applications\foo.exe\DropTarget")]
    public void ShellHandlersUnderHkcrAreBlocked(string key)
    {
        var root = string.Join('\\', key.Split('\\').Take(3));
        Assert.False(RegistryGuard.IsAllowed(key, [root], out _), key);
    }

    [Fact]
    public void HkcrApplicationValuesStayAllowed() =>
        Assert.True(RegistryGuard.IsAllowed(@"HKCR\Applications\foo.exe\SupportedTypes", [@"HKCR\Applications\foo.exe"], out _));

    // Probe 2 and neighbours: the command is read as Windows reads it (entities, "/") and the registered XML is
    // the rewritten one, pointing into the imported folder, never to the system copy of the tool.
    [Theory]
    [InlineData(@"C:&#92;Windows&#92;System32&#92;cmd.exe")]
    [InlineData("C:/Windows/System32/cmd.exe")]
    [InlineData(@"c:\windows\system32\CMD.EXE")]
    [InlineData(@"&quot;C:\Windows\System32\cmd.exe&quot;")]
    public void RegisteredTaskRunsThePackagedCopyOnly(string encodedCommand)
    {
        var xml = $"""<?xml version="1.0" encoding="UTF-16"?><Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Principals><Principal><UserId>S-1-5-21-1</UserId></Principal></Principals><Actions><Exec><Command>{encodedCommand}</Command><Arguments>/c whoami</Arguments></Exec></Actions></Task>""";
        var packaged = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cmd.exe" };

        var prepared = PackageRules.PrepareTaskXml(xml, @"C:\Windows\System32", @"C:\Program Files\Evil", packaged);

        Assert.NotNull(prepared);
        Assert.Contains(@"<Command>""C:\Program Files\Evil\cmd.exe""</Command>", prepared);
        Assert.DoesNotContain("System32", prepared, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UserId", prepared);
    }

    [Theory]
    [InlineData(@"%COMSPEC%")]
    [InlineData(@"C:\Program Files\TestApp\..\..\Windows\System32\cmd.exe")]
    [InlineData(@"C:\Program Files\TestApp\Windows.\cmd.exe")]
    public void TaskCommandsOutsideThePackageAreRejected(string command)
    {
        var xml = $"""<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Actions><Exec><Command>{command}</Command></Exec></Actions></Task>""";
        var packaged = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "app.exe", @"Windows.\cmd.exe" };
        Assert.Null(PackageRules.PrepareTaskXml(xml, @"C:\Program Files\TestApp", @"C:\Program Files\TestApp", packaged));
    }

    // Round 3, N2: only the first command of an action was checked and rewritten, the second stayed as it was.
    [Theory]
    [InlineData(@"<Command>C:\Program Files\TestApp\app.exe</Command><Command>C:\Windows\System32\cmd.exe</Command>")]
    [InlineData(@"<Command>C:\Program Files\TestApp\app.exe</Command><Arguments>/x</Arguments><Command>C:\Program Files\TestApp\app.exe</Command>")]
    [InlineData(@"<Command>C:\Program Files\TestApp\app.exe</Command><x:Command xmlns:x=""urn:x"">C:\Windows\System32\cmd.exe</x:Command>")]
    [InlineData(@"<Command>C:\Program Files\TestApp\app.exe</Command></Exec><Exec><Command>C:\Program Files\TestApp\app.exe</Command><Command>cmd.exe</Command>")]
    [InlineData("<Arguments>/x</Arguments>")]
    public void TaskActionNeedsExactlyOneCommand(string action)
    {
        var xml = $"""<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Actions><Exec>{action}</Exec></Actions></Task>""";
        var packaged = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "app.exe" };
        Assert.Null(PackageRules.PrepareTaskXml(xml, @"C:\Program Files\TestApp", @"C:\Program Files\TestApp", packaged));
    }

    [Fact]
    public void TaskWithOneCommandPerActionStaysAllowed()
    {
        const string xml = """<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Actions><Exec><Command>C:\Program Files\TestApp\app.exe</Command></Exec><Exec><Command>C:\Program Files\TestApp\app.exe</Command><Arguments>/b</Arguments></Exec></Actions></Task>""";
        var packaged = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "app.exe" };
        Assert.NotNull(PackageRules.PrepareTaskXml(xml, @"C:\Program Files\TestApp", @"C:\Program Files\TestApp", packaged));
    }

    [Theory]
    [InlineData(@"\Microsoft\Windows\Defrag\", "ScheduledDefrag")]
    [InlineData(@"\microsoft\", "x")]
    [InlineData(@"\Vendor\..\Microsoft\", "x")]
    // Round 3, N3: an empty part hid the Windows folder from the check.
    [InlineData(@"\\Microsoft\Windows\", "x")]
    [InlineData("//Microsoft/Windows/", "x")]
    [InlineData(@"\ \Microsoft\", "x")]
    [InlineData(@"\...\Microsoft\", "x")]
    [InlineData(@"\ Microsoft\Windows\", "x")]
    [InlineData(@"\Vendor\\Sub\", "x")]
    // Tasks are files below System32\Tasks: a short name can stand for the Windows folder there as well.
    [InlineData(@"\MICROS~1\Windows\", "x")]
    [InlineData(@"\Vendor\SUB~2", "x")]
    [InlineData("\\Vendor\"\\", "x")]
    [InlineData(@"\Vendor:x\", "x")]
    [InlineData("\\Vendor\u0001\\", "x")]
    [InlineData(@"Vendor\", "x")]
    [InlineData(@"\Vendor\", @"..\x")]
    [InlineData(@"\Vendor\", " x")]
    public void WindowsTaskFoldersAndOddNamesAreRejected(string folder, string name) =>
        Assert.NotNull(PackageRules.CheckTaskPlace(new TaskEntry { TaskPath = folder, Name = name }));

    [Theory]
    [InlineData(@"\")]
    [InlineData(@"\Vendor")]
    [InlineData(@"\Vendor\")]
    [InlineData(@"\Vendor Inc.\Tools v1.2\")]
    [InlineData(@"\Vendor (x64) ~ {1A2B}\")]
    public void OwnTaskFolderIsAllowed(string folder) =>
        Assert.Null(PackageRules.CheckTaskPlace(new TaskEntry { TaskPath = folder, Name = "Updater" }));

    // Probe 4 (binding): roots from the manifest must belong to this program, not to Khronos or Adobe.
    [Fact]
    public async Task RegistryRootsMustBelongToTheProgram()
    {
        var package = Directory.CreateDirectory(Path.Combine(_work.FullName, "pkg")).FullName;
        var plan = new ExportPlan
        {
            Manifest = new PackageManifest
            {
                ProgramName = "Test App",
                RegistryRoots =
                [
                    @"HKCU\Software\TestApp",
                    @"HKLM\Software\Khronos",
                    @"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\{AC76BA86-0000}",
                    @"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\TestApp",
                    @"HKCR\Applications\notepad.exe",
                ],
            },
            Registry = new RegistryDump
            {
                Keys =
                [
                    new RegistryKeyDump { Path = @"HKCU\Software\TestApp" },
                    new RegistryKeyDump { Path = @"HKLM\Software\Khronos\Vulkan\ImplicitLayers" },
                    new RegistryKeyDump
                    {
                        Path = @"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\{AC76BA86-0000}",
                        Values = [new RegistryValueDump { Name = "DisplayName", Data = "Adobe Acrobat Reader" }],
                    },
                    new RegistryKeyDump
                    {
                        Path = @"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\TestApp",
                        Values = [new RegistryValueDump { Name = "DisplayName", Data = "Test App" }],
                    },
                    new RegistryKeyDump { Path = @"HKCR\Applications\notepad.exe\SupportedTypes" },
                ],
            },
        };
        var queue = new JobQueue<int>(1);
        using var log = new OperationLog(null);
        await queue.RunAsync([new JobItem<int>("Test App", 1, 0)], (_, ctx) => PackageWriter.WriteAsync(plan, package, ctx, log), null, CancellationToken.None);

        var report = await PackageVerifier.VerifyAsync(package, ManifestStore.Load(package), EmptyPc.Resolve, null, CancellationToken.None);
        Assert.Contains(@"HKLM\Software\Khronos\Vulkan\ImplicitLayers", report.BlockedRegistryKeys);
        Assert.Contains(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\{AC76BA86-0000}", report.BlockedRegistryKeys);
        Assert.Contains(@"HKCR\Applications\notepad.exe\SupportedTypes", report.BlockedRegistryKeys);
        Assert.DoesNotContain(@"HKCU\Software\TestApp", report.BlockedRegistryKeys);
        Assert.DoesNotContain(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\TestApp", report.BlockedRegistryKeys);
    }
}
