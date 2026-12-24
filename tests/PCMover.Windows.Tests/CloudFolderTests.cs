using System.Diagnostics;
using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Windows.Tests;

/// <summary>
/// OneDrive marks its folders as reparse points, and it often holds the user's Documents and Desktop. Such a folder is no
/// link: it leads nowhere else, so the import writes into it. The test marks a folder with a tag of its own.
/// </summary>
public sealed class CloudFolderTests : IDisposable
{
    private readonly DirectoryInfo _documents = Directory.CreateTempSubdirectory("pcmover-cloud-");

    public void Dispose() => _documents.Delete(recursive: true);

    [Fact]
    public void AMarkedFolderThatIsNoLinkStaysOpen()
    {
        var folder = Path.Combine(_documents.FullName, "TestApp");
        ReparsePoints.Mark(folder, ReparsePoints.OwnTag);
        Assert.True(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint));

        Assert.Null(PathGuard.FindFolderLink(_documents.FullName, "TestApp"));
        Assert.Null(PackageRules.BlockedPlace(new PackageManifest { ProgramName = "Test App" },
            new PackageFile { Root = KnownRoot.Documents, TargetPath = @"TestApp\notes.txt", Kind = FileKind.Document }, _ => _documents.FullName));
    }

    [Fact]
    public void AJunctionNobodyMayReadIsStillALink()
    {
        // Where it leads cannot be read then, so it must not pass for a plain folder.
        var link = Path.Combine(_documents.FullName, "TestApp");
        Run("cmd.exe", $"/d /c mklink /J \"{link}\" \"{Directory.CreateDirectory(Path.Combine(_documents.FullName, "elsewhere")).FullName}\"");
        Run("icacls.exe", $"\"{link}\" /L /deny *S-1-1-0:(S)");
        try
        {
            AssertIsALinkToAnUnknownPlace(link);
        }
        finally
        {
            Run("icacls.exe", $"\"{link}\" /L /remove:d *S-1-1-0");
            Directory.Delete(link);
        }
    }

    // Spellings of a place that only Windows itself understands: .NET takes them for a path below the current folder. A
    // junction of this kind can lead into the profile, or be the way to the user's Documents.
    [Theory]
    [InlineData(@"\??\Volume{01234567-89ab-cdef-0123-456789abcdef}\Users\me\App")]
    [InlineData(@"\??\GLOBALROOT\Device\HarddiskVolume99\Users\me\App")]
    [InlineData(@"\??\HarddiskVolume99\Users\me\App")]
    [InlineData(@"\Device\HarddiskVolume99\Users\me\App")]
    [InlineData(@"\DosDevices\C:\Users\me\App")]
    [InlineData(@"\GLOBAL??\C:\Users\me\App")]
    [InlineData(@"\??\Global\C:\Users\me\App")]
    public void AJunctionThatNamesNoDriveLetterIsALinkToAnUnknownPlace(string target)
    {
        var link = Path.Combine(_documents.FullName, "TestApp");
        ReparsePoints.MakeJunction(link, target);
        try
        {
            AssertIsALinkToAnUnknownPlace(link);
            // As the way to Documents: any folder of the drive may be the user's Documents then.
            Assert.Contains("eigenen Regeln", PackageRules.CheckInstallFolder(new PackageManifest { InstallRoot = KnownRoot.SystemDrive, InstallRelativePath = @"Daten\Foo" },
                root => root switch { KnownRoot.SystemDrive => _documents.FullName, KnownRoot.Documents => link, _ => "" }), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void ALinkOfAnUnknownKindIsALinkToAnUnknownPlace()
    {
        var link = Path.Combine(_documents.FullName, "TestApp");
        ReparsePoints.Mark(link, ReparsePoints.OwnLinkTag);
        AssertIsALinkToAnUnknownPlace(link);
    }

    private void AssertIsALinkToAnUnknownPlace(string link)
    {
        string? Blocked(KnownRoot root, FileKind kind) => PackageRules.BlockedPlace(new PackageManifest { ProgramName = "Test App" },
            new PackageFile { Root = root, TargetPath = @"TestApp\a.dat", Kind = kind }, _ => _documents.FullName);

        Assert.Equal(link, PathGuard.FindFolderLink(_documents.FullName, "TestApp"));
        Assert.Contains("Ordner-Verknüpfung", Blocked(KnownRoot.Documents, FileKind.Document), StringComparison.Ordinal);
        Assert.Contains("Ordner-Verknüpfung", Blocked(KnownRoot.LocalAppData, FileKind.Settings), StringComparison.Ordinal);
        Assert.Equal("Unknown", ProgramPlaces.Of(Path.Combine(link, "svc.exe"), [], [_documents.FullName]).ToString());
    }

    private static void Run(string tool, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(tool, arguments) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}
