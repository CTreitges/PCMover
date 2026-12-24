using System.Diagnostics;
using PCMover.Core.Model;
using PCMover.Core.Safety;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>
/// The export must name the real install folder, however many junctions lead to it, because the import refuses second
/// names. The drive of a PC with the old folder names of Windows is built in a temp folder, in German and in English,
/// once with the profile on another drive.
/// </summary>
public sealed class InstallPathTests : IDisposable
{
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("pcmover-split-");
    private readonly List<string> _links = [];
    private string _pc = "pc";

    public void Dispose()
    {
        // The links first, each by itself: the recursive delete would unmount a junction, which only an admin may do.
        _links.ForEach(Directory.Delete);
        _work.Delete(recursive: true);
    }

    public static TheoryData<bool, string> Ways()
    {
        var ways = new TheoryData<bool, string>();
        foreach (var movedProfile in new[] { false, true })
        {
            foreach (var way in new[]
            {
                @"Users\me\AppData\Local\Foo",
                @"Users\me\AppData\Local\Anwendungsdaten\Foo",
                @"Users\me\AppData\Local\Anwendungsdaten\Anwendungsdaten\Foo",
                @"Users\me\Lokale Einstellungen\Anwendungsdaten\Foo",
                @"Users\me\Local Settings\Application Data\Foo",
                @"Dokumente und Einstellungen\me\Lokale Einstellungen\Anwendungsdaten\Foo",
            })
            {
                ways.Add(movedProfile, way);
            }
        }
        return ways;
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public void EveryWayToTheInstallFolderGivesItsRealPlace(bool movedProfile, string way)
    {
        BuildDrive(movedProfile);
        Assert.Equal((KnownRoot.LocalAppData, "Foo", true), WindowsRoots.Split(OnDrive(way), Root));

        // Whether the program is still there makes no difference, and the import takes what the export names.
        Directory.CreateDirectory(OnDrive(@"Users\me\AppData\Local\Foo"));
        var (root, relative, _) = WindowsRoots.Split(OnDrive(way), Root);
        Assert.Equal((KnownRoot.LocalAppData, "Foo"), (root, relative));
        Assert.Null(PackageRules.CheckInstallFolder(new PackageManifest { InstallRoot = root, InstallRelativePath = relative }, Root));
    }

    [Theory]
    [InlineData(@"Tools\Foo", KnownRoot.SystemDrive, @"Tools\Foo", false)]
    [InlineData(@"Program Files\Foo", KnownRoot.ProgramFiles, "Foo", true)]
    [InlineData(@"Programme\Foo", KnownRoot.ProgramFiles, "Foo", true)]
    // The user moved this one: it keeps the name it is registered with.
    [InlineData(@"Users\me\AppData\Local\Moved\Foo", KnownRoot.LocalAppData, @"Moved\Foo", true)]
    public void OtherPlacesStayAsTheyAre(string path, KnownRoot root, string relative, bool known)
    {
        BuildDrive(movedProfile: false);
        Assert.Equal((root, relative, known), WindowsRoots.Split(OnDrive(path), Root));
    }

    // A folder the user moved himself lies behind a second name of Windows: the export stops at the name the import takes
    // and does not follow the user's junction to the other drive (review round 3 of the draft).
    [Theory]
    [InlineData(@"Programme\Moved\Foo", KnownRoot.ProgramFiles, @"Moved\Foo")]
    [InlineData(@"Programme\Moved", KnownRoot.ProgramFiles, "Moved")]
    [InlineData(@"Users\me\AppData\Local\Anwendungsdaten\Moved\Foo", KnownRoot.LocalAppData, @"Moved\Foo")]
    [InlineData(@"Users\me\AppData\Local\Anwendungsdaten\Anwendungsdaten\Moved\Foo", KnownRoot.LocalAppData, @"Moved\Foo")]
    [InlineData(@"Users\me\Lokale Einstellungen\Moved\Foo", KnownRoot.LocalAppData, @"Moved\Foo")]
    [InlineData(@"Dokumente und Einstellungen\me\AppData\Local\Moved\Foo", KnownRoot.LocalAppData, @"Moved\Foo")]
    public void AFolderTheUserMovedIsFoundBehindASecondName(string path, KnownRoot expectedRoot, string expected)
    {
        foreach (var movedProfile in new[] { false, true })
        {
            BuildDrive(movedProfile, movedProfile ? "moved" : "plain");

            var (root, relative, known) = WindowsRoots.Split(OnDrive(path), Root);

            Assert.Equal((expectedRoot, expected, true), (root, relative, known));
            Assert.Null(PackageRules.CheckInstallFolder(new PackageManifest { InstallRoot = root, InstallRelativePath = relative }, Root));
        }
    }

    [Fact]
    public void AProgramRegisteredUnderTheRealPlaceOfAMovedProfileIsFound()
    {
        BuildDrive(movedProfile: true);
        Assert.Equal((KnownRoot.LocalAppData, "Foo", true), WindowsRoots.Split(Path.Combine(_work.FullName, _pc, "D", "me", "AppData", "Local", "Foo"), Root));
    }

    // A junction the user set up on this PC is not on the other one, so the import takes the folder there. What Windows
    // sets up itself is on both, and so is the place behind it.
    [Theory]
    [InlineData(@"ToOtherDrive\Foo", true)]
    [InlineData(@"ToTools\Foo", true)]
    [InlineData(@"Tools\Foo", true)]
    [InlineData(@"ToProfile\Foo", false)]
    [InlineData(@"Dokumente und Einstellungen\me\Foo", false)]
    [InlineData(@"Programme", false)]
    [InlineData(@"Users\me\AppData\Local\Microsoft\Foo", false)]
    public void TheExportAsksWhatTheOtherPcWillSay(string path, bool taken)
    {
        BuildDrive(movedProfile: false);
        MakeJunction(OnDrive("ToOtherDrive"), Directory.CreateDirectory(Path.Combine(_work.FullName, _pc, "D", "Tools")).FullName);
        MakeJunction(OnDrive("ToTools"), Directory.CreateDirectory(OnDrive("Tools")).FullName);
        MakeJunction(OnDrive("ToProfile"), OnDrive(@"Users\me"));

        var problem = WindowsRoots.InstallFolderProblem(OnDrive(path), Root);

        Assert.True((problem is null) == taken, problem ?? "taken");
    }

    [Fact]
    public void JunctionsThatLeadInACircleKeepTheRegisteredName()
    {
        BuildDrive(movedProfile: false);
        MakeJunction(OnDrive("A"), OnDrive("B"));
        MakeJunction(OnDrive("B"), OnDrive("A"));
        Assert.Equal((KnownRoot.SystemDrive, @"A\Foo", false), WindowsRoots.Split(OnDrive(@"A\Foo"), Root));
    }

    private string OnDrive(string relative) => Path.Combine(_work.FullName, _pc, "C", relative);

    private string Root(KnownRoot root) => root switch
    {
        KnownRoot.SystemDrive => OnDrive(""),
        KnownRoot.ProgramFiles => OnDrive("Program Files"),
        KnownRoot.ProgramFilesX86 => OnDrive("Program Files (x86)"),
        KnownRoot.LocalAppData => OnDrive(@"Users\me\AppData\Local"),
        KnownRoot.RoamingAppData => OnDrive(@"Users\me\AppData\Roaming"),
        _ => OnDrive(@"Users\me\" + root),
    };

    /// <param name="pc">Folder of its own for a second PC in the same test.</param>
    private void BuildDrive(bool movedProfile, string pc = "pc")
    {
        _pc = pc;
        var profile = movedProfile ? Path.Combine(_work.FullName, _pc, "D", "me") : OnDrive(@"Users\me");
        var local = Directory.CreateDirectory(Path.Combine(profile, "AppData", "Local")).FullName;
        Directory.CreateDirectory(OnDrive("Users"));
        if (movedProfile)
        {
            MakeJunction(OnDrive(@"Users\me"), profile);
        }
        MakeJunction(OnDrive("Programme"), Directory.CreateDirectory(OnDrive("Program Files")).FullName);
        MakeJunction(OnDrive(@"Program Files\Moved"), Directory.CreateDirectory(Path.Combine(_work.FullName, _pc, "E", "Programs")).FullName);
        MakeJunction(OnDrive("Dokumente und Einstellungen"), OnDrive("Users"));
        MakeJunction(Path.Combine(profile, "Lokale Einstellungen"), local);
        MakeJunction(Path.Combine(profile, "Local Settings"), local);
        MakeJunction(Path.Combine(local, "Anwendungsdaten"), local);
        MakeJunction(Path.Combine(local, "Application Data"), local);
        MakeJunction(Path.Combine(local, "Moved"), Directory.CreateDirectory(Path.Combine(_work.FullName, _pc, "E")).FullName);
    }

    private void MakeJunction(string link, string target)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true };
        using var mklink = Process.Start(start)!;
        mklink.StandardOutput.ReadToEnd();
        mklink.WaitForExit();
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint), $"no junction: {link}");
        // Newest first, so that a link is removed before the one it lies behind.
        _links.Insert(0, link);
    }
}
