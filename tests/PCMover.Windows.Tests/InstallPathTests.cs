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

    private string OnDrive(string relative) => Path.Combine(_work.FullName, "C", relative);

    private string Root(KnownRoot root) => root switch
    {
        KnownRoot.SystemDrive => OnDrive(""),
        KnownRoot.ProgramFiles => OnDrive("Program Files"),
        KnownRoot.ProgramFilesX86 => OnDrive("Program Files (x86)"),
        KnownRoot.LocalAppData => OnDrive(@"Users\me\AppData\Local"),
        KnownRoot.RoamingAppData => OnDrive(@"Users\me\AppData\Roaming"),
        _ => OnDrive(@"Users\me\" + root),
    };

    private void BuildDrive(bool movedProfile)
    {
        var profile = movedProfile ? Path.Combine(_work.FullName, "D", "me") : OnDrive(@"Users\me");
        var local = Directory.CreateDirectory(Path.Combine(profile, "AppData", "Local")).FullName;
        Directory.CreateDirectory(OnDrive("Users"));
        if (movedProfile)
        {
            MakeJunction(OnDrive(@"Users\me"), profile);
        }
        MakeJunction(OnDrive("Programme"), Directory.CreateDirectory(OnDrive("Program Files")).FullName);
        MakeJunction(OnDrive("Dokumente und Einstellungen"), OnDrive("Users"));
        MakeJunction(Path.Combine(profile, "Lokale Einstellungen"), local);
        MakeJunction(Path.Combine(profile, "Local Settings"), local);
        MakeJunction(Path.Combine(local, "Anwendungsdaten"), local);
        MakeJunction(Path.Combine(local, "Application Data"), local);
        MakeJunction(Path.Combine(local, "Moved"), Directory.CreateDirectory(Path.Combine(_work.FullName, "E")).FullName);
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
