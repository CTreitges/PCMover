using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Safety;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>
/// Services and tasks with a system account must not start from the user profile, by whatever name the folder is reached.
/// The importer gets lists instead of sc.exe and the Task Scheduler; the junctions lie on a drive built in a temp folder.
/// </summary>
public sealed class ProgramPlacesTests : IDisposable
{
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("pcmover-places-");
    private readonly List<string> _links = [];

    public void Dispose()
    {
        // The links first, each by itself: the recursive delete would unmount a junction, which only an admin may do.
        _links.ForEach(Directory.Delete);
        _work.Delete(recursive: true);
    }

    public static TheoryData<string, string> RealPlaces()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var drive = WindowsRoots.Resolve(KnownRoot.SystemDrive);
        return new()
        {
            { Path.Combine(WindowsRoots.Resolve(KnownRoot.LocalAppData), @"Programs\PCMoverTest\svc.exe"), "UserProfile" },
            { Path.Combine(WindowsRoots.Resolve(KnownRoot.RoamingAppData), @"PCMoverTest\svc.exe"), "UserProfile" },
            { Path.Combine(profile, @"PCMoverTest\svc.exe").ToUpperInvariant().Replace('\\', '/'), "UserProfile" },
            { Path.Combine(Path.GetDirectoryName(profile)!, @"Public\PCMoverTest\svc.exe"), "UserProfile" },
            // Other spellings that Windows reads as the same place; only the XML of an external command can hold them.
            { @"%USERPROFILE%\PCMoverTest\svc.exe", "UserProfile" },
            { @"\\?\" + Path.Combine(profile, "svc.exe"), "UserProfile" },
            { profile[2..] + @"\svc.exe", "UserProfile" },
            { drive + @"Windows\..\" + profile[3..] + @"\svc.exe", "UserProfile" },
            { drive + @"PCMoverTest\svc.exe", "Open" },
            { @"Q:\PCMoverTest\svc.exe", "Open" },
            { Path.Combine(WindowsRoots.Resolve(KnownRoot.ProgramFiles), @"PCMoverTest\svc.exe"), "Protected" },
            { Path.Combine(WindowsRoots.Resolve(KnownRoot.ProgramFilesX86), @"PCMoverTest\svc.exe"), "Protected" },
            { @"%SystemRoot%\System32\cmd.exe", "Protected" },
            { "cmd.exe", "Protected" },
        };
    }

    [Theory]
    [MemberData(nameof(RealPlaces))]
    public void PlacesOnThisPc(string file, string place) => Assert.Equal(place, ProgramPlaces.Of(file).ToString());

    [Theory]
    // Into the profile, over one junction or two.
    [InlineData(@"Program Files\Linked\svc.exe", "UserProfile")]
    [InlineData(@"Program Files\Chain\svc.exe", "UserProfile")]
    // Out of the profile: the user can point the junction somewhere else.
    [InlineData(@"Users\me\Out\svc.exe", "UserProfile")]
    [InlineData(@"Program Files\Moved\svc.exe", "Open")]
    [InlineData(@"Tools\Back\svc.exe", "Open")]
    [InlineData(@"Program Files\Foo\svc.exe", "Protected")]
    // The end of a circle cannot be told, nor that of a junction that names its drive without a letter.
    [InlineData(@"Program Files\Circle1\svc.exe", "Unknown")]
    [InlineData(@"Program Files\Volume\svc.exe", "Unknown")]
    public void AJunctionDoesNotHideThePlace(string file, string place)
    {
        foreach (var folder in new[] { @"Users\me\App", @"Program Files\Foo", "Tools" })
        {
            Directory.CreateDirectory(OnDrive(folder));
        }
        MakeJunction(@"Program Files\Linked", @"Users\me\App");
        MakeJunction(@"Tools\Hop", @"Users\me\App");
        MakeJunction(@"Program Files\Chain", @"Tools\Hop");
        MakeJunction(@"Users\me\Out", @"Program Files\Foo");
        MakeJunction(@"Program Files\Moved", "Tools");
        MakeJunction(@"Tools\Back", @"Program Files\Foo");
        MakeJunction(@"Program Files\Circle1", @"Program Files\Circle2");
        MakeJunction(@"Program Files\Circle2", @"Program Files\Circle1");
        var drive = Path.GetPathRoot(_work.FullName)!;
        var volume = new StringBuilder(60);
        Assert.True(GetVolumeNameForVolumeMountPoint(drive, volume, volume.Capacity));
        MakeJunction(@"Program Files\Volume", volume + OnDrive(@"Users\me\App")[drive.Length..]);

        Assert.Equal(place, ProgramPlaces.Of(OnDrive(file), [OnDrive("Users")], [OnDrive("Program Files")]).ToString());
    }

    [Fact]
    public void AShortNameDoesNotHideThePlace()
    {
        var profiles = Directory.CreateDirectory(OnDrive("Lange Benutzerprofile")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(profiles, "Christine Mustermann")).FullName;
        var name = new StringBuilder(300);
        Assert.NotEqual(0, GetShortPathName(folder, name, name.Capacity));
        // The drive may have short names switched off; then there is none to try, and Windows opens none either.
        if (!Path.GetFileName(name.ToString()).Contains('~'))
        {
            return;
        }

        // The file itself does not exist, only its folder.
        Assert.Equal("UserProfile", ProgramPlaces.Of(name + @"\sub\svc.exe", [profiles], [OnDrive("Program Files")]).ToString());
    }

    [Theory]
    [InlineData(null, @"Program Files", null)]
    [InlineData(KnownRoot.LocalAppData, @"Programs", "nicht angelegt")]
    [InlineData(KnownRoot.SystemDrive, "", "meist jeder Benutzer")]
    public async Task AServiceIsNotCreatedFromTheUserProfile(KnownRoot? root, string folder, string? report)
    {
        var install = Path.Combine(root is { } r ? WindowsRoots.Resolve(r) : WindowsRoots.Resolve(KnownRoot.SystemDrive), folder, "PCMoverTest");
        var name = "PCMoverPlace" + Guid.NewGuid().ToString("N");
        var manifest = new PackageManifest { Services = [new ServiceEntry { Name = name, ExecutableRelativeToInstall = "svc.exe", Account = ServiceAccounts.LocalService }] };
        var calls = new List<string[]>();
        var notes = new List<string>();
        using var log = new OperationLog(null);

        await WindowsImporter.CreateServicesAsync(manifest, install, [], new ImportOptions(), log, notes, (arguments, _) =>
        {
            calls.Add(arguments);
            return Task.FromResult(new ProcessResult(0, ""));
        }, CancellationToken.None);

        AssertReport(name, "Dienst", report, notes, log, created: calls.Count == 1);
    }

    [Theory]
    [InlineData("S-1-5-18", @"%LOCALAPPDATA%\Programs", "nicht angelegt")]
    [InlineData("S-1-5-19", @"%LOCALAPPDATA%\Programs", "nicht angelegt")]
    [InlineData("S-1-5-18", @"%SystemDrive%", "meist jeder Benutzer")]
    [InlineData("S-1-5-18", @"%ProgramFiles%", null)]
    // Runs as the importing user, whose folder it is.
    [InlineData("S-1-5-21-1-2-3-500", @"%LOCALAPPDATA%\Programs", null)]
    public async Task ATaskWithASystemAccountIsNotCreatedFromTheUserProfile(string account, string folder, string? report)
    {
        // As a packaged program and as an external command the user allowed.
        foreach (var external in new[] { false, true })
        {
            var install = Environment.ExpandEnvironmentVariables(folder) + @"\PCMoverTest";
            var manifest = new PackageManifest { InstallLocation = install, ScheduledTasks = [new TaskEntry { Name = "Test", TaskPath = "\\", XmlFile = "t.xml" }] };
            var label = PackageVerifier.Report.TaskLabel(manifest.ScheduledTasks[0]);
            var xml = $"""<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Principals><Principal><UserId>{account}</UserId></Principal></Principals><Actions><Exec><Command>{install}\app.exe</Command></Exec></Actions></Task>""";
            var registered = new List<string>();
            var notes = new List<string>();
            using var log = new OperationLog(null);

            await WindowsImporter.RegisterTasksAsync(new Dictionary<string, string> { [label] = xml }, external ? [] : ["app.exe"], manifest, install, external ? [label] : [],
                ConflictChoice.Install, new ImportOptions { AllowExternalCommands = external }, log, notes, (path, _, _, _) =>
                {
                    registered.Add(path);
                    return Task.FromResult<string?>(null);
                }, CancellationToken.None);

            notes.RemoveAll(n => n.StartsWith("Aufgabe läuft als", StringComparison.Ordinal));
            AssertReport("Test", "Aufgabe", report, notes, log, created: registered.Count == 1);
        }
    }

    private static void AssertReport(string name, string what, string? expected, List<string> notes, OperationLog log, bool created)
    {
        Assert.Equal(expected != "nicht angelegt", created);
        Assert.Equal(!created, log.Lines.Any(l => l.Contains(" BLOCKED ", StringComparison.Ordinal)));
        if (expected is null)
        {
            Assert.Empty(notes);
            return;
        }
        var note = Assert.Single(notes);
        Assert.StartsWith(what, note, StringComparison.Ordinal);
        Assert.Contains(expected, note, StringComparison.Ordinal);
        // The name comes from the package, so it stands behind the reason.
        Assert.EndsWith(": " + name, note, StringComparison.Ordinal);
    }

    private string OnDrive(string relative) => Path.Combine(_work.FullName, "C", relative);

    private void MakeJunction(string link, string target)
    {
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{OnDrive(link)}\" \"{OnDrive(target)}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        mklink.StandardOutput.ReadToEnd();
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
        _links.Add(OnDrive(link));
    }

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, StringBuilder volumeName, int size);

    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetShortPathName(string path, StringBuilder shortPath, int size);
}
