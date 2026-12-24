using System.Diagnostics;
using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>
/// The export takes what lies in folders OneDrive marks as its own, but follows no link and downloads nothing. The folders
/// are marked with a tag of their own, a file that is only in the cloud with the attribute "offline".
/// </summary>
public sealed class CloudExportTests : IDisposable
{
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("pcmover-cloudexport-");

    private string Documents => Path.Combine(_work.FullName, "Documents");

    private readonly List<string> _links = [];

    public void Dispose()
    {
        // Deleting the whole folder fails at a junction ("access denied"), deleting the link itself does not.
        _links.ForEach(Directory.Delete);
        _work.Delete(recursive: true);
    }

    [Fact]
    public void AFolderOfOneDriveIsFoundALinkIsNot()
    {
        var own = Path.Combine(Documents, "TestApp");
        ReparsePoints.Mark(own, ReparsePoints.OwnTag);
        Assert.Equal([own], WindowsExporter.MatchingFolders(Documents, ProgramKeywords.From("Test App"), appData: false));

        Junction(Path.Combine(Documents, "OtherApp"), Directory.CreateDirectory(Path.Combine(_work.FullName, "elsewhere")).FullName);
        Assert.Empty(WindowsExporter.MatchingFolders(Documents, ProgramKeywords.From("Other App"), appData: false));
    }

    [Fact]
    public void AVendorFolderOfOneDriveIsSearchedALinkIsNot()
    {
        ReparsePoints.Mark(Path.Combine(Documents, "Vendor"), ReparsePoints.OwnTag);
        var own = Directory.CreateDirectory(Path.Combine(Documents, "Vendor", "TestApp")).FullName;
        Directory.CreateDirectory(Path.Combine(_work.FullName, "elsewhere", "TestApp"));
        Junction(Path.Combine(Documents, "Linked"), Path.Combine(_work.FullName, "elsewhere"));

        Assert.Equal([own], WindowsExporter.MatchingFolders(Documents, ProgramKeywords.From("Test App"), appData: true));
    }

    [Fact]
    public async Task FilesInAFolderOfOneDriveArePackedLinksAreNotFollowed()
    {
        var app = Path.Combine(Documents, "TestApp");
        ReparsePoints.Mark(app, ReparsePoints.OwnTag);
        ReparsePoints.Mark(Path.Combine(app, "sub"), ReparsePoints.OwnTag);
        File.WriteAllText(Path.Combine(app, "notes.txt"), "notes");
        File.WriteAllText(Path.Combine(app, "sub", "more.txt"), "more");
        var elsewhere = Directory.CreateDirectory(Path.Combine(_work.FullName, "elsewhere")).FullName;
        File.WriteAllText(Path.Combine(elsewhere, "secret.txt"), "secret");
        Junction(Path.Combine(app, "link"), elsewhere);
        Junction(Path.Combine(app, "circle"), app);

        var (plan, files, _) = await Export(app);

        Assert.Equal([@"TestApp\notes.txt", @"TestApp\sub\more.txt"], files);
        Assert.Equal(9, plan.EstimateBytes());
        Assert.Null(plan.CloudNote);
    }

    [Fact]
    public async Task AMarkedFolderNobodyCanOpenDoesNotStopTheExport()
    {
        // Left behind by a program that is gone. Without the directory bit Windows opens it only through its owner.
        const uint ownerless = 0x00000042;
        var app = Directory.CreateDirectory(Path.Combine(Documents, "TestApp")).FullName;
        File.WriteAllText(Path.Combine(app, "notes.txt"), "notes");
        foreach (var folder in new[] { Path.Combine(Documents, "Orphan"), Path.Combine(app, "orphan") })
        {
            ReparsePoints.Mark(folder, ownerless);
            _links.Add(folder);
        }

        Assert.Equal([app], WindowsExporter.MatchingFolders(Documents, ProgramKeywords.From("Test App"), appData: true));
        var (plan, files, _) = await Export(app);
        Assert.Equal([@"TestApp\notes.txt"], files);
        Assert.Equal(5, plan.EstimateBytes());
    }

    [Fact]
    public async Task AFolderOfOneDriveWithALongPathIsPackedToo()
    {
        var app = Path.Combine(Documents, "TestApp");
        var deep = Path.Combine(app, new string('a', 120), new string('b', 120), "sub");
        ReparsePoints.Mark(@"\\?\" + deep, ReparsePoints.OwnTag);
        File.WriteAllText(Path.Combine(deep, "far down.txt"), "text");

        var (_, files, _) = await Export(app);

        Assert.EndsWith(@"\sub\far down.txt", Assert.Single(files), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Foo 7-x86", false)]
    [InlineData("Foo (32-bit)", false)]
    [InlineData("Foo 7-x64", true)]
    [InlineData("Foo", true)]
    public void A32BitProgramDoesNotTakeTheFolderOfThe64BitEdition(string program, bool programFiles) =>
        Assert.Equal(programFiles, ProgramScanner.RootsFor(program).Contains(KnownRoot.ProgramFiles));

    [Fact]
    public async Task FilesThatAreOnlyInTheCloudAreLeftOutAndNamed()
    {
        var app = Directory.CreateDirectory(Path.Combine(Documents, "TestApp")).FullName;
        File.WriteAllText(Path.Combine(app, "here.txt"), "here");
        foreach (var name in new[] { "far.txt", "further.txt" })
        {
            var file = Path.Combine(app, name);
            File.WriteAllText(file, "not here");
            File.SetAttributes(file, FileAttributes.Offline);
        }

        var (plan, files, log) = await Export(app);

        Assert.Equal([@"TestApp\here.txt"], files);
        Assert.Equal(4, plan.EstimateBytes());
        Assert.Equal(2, plan.OnlyInCloud);
        Assert.Contains(log, l => l.Contains(@"SKIPPED Documents\TestApp\far.txt", StringComparison.Ordinal) && l.Contains("nur in der Cloud / only in the cloud", StringComparison.Ordinal));
        Assert.Contains(log, l => l.Contains("2 Dateien liegen nur in der Cloud und fehlen im Paket / 2 files are only in the cloud and not in the package", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ASingleFileThatIsOnlyInTheCloudIsLeftOutToo()
    {
        // A shortcut on a desktop that OneDrive holds.
        Directory.CreateDirectory(Documents);
        var link = Path.Combine(Documents, "Test App.lnk");
        File.WriteAllText(link, "link");
        File.SetAttributes(link, FileAttributes.Offline);

        var (plan, files, _) = await Export(link);

        Assert.Empty(files);
        Assert.Equal(0, plan.EstimateBytes());
        Assert.Equal(1, plan.OnlyInCloud);
    }

    private async Task<(ExportPlan Plan, List<string> Files, IReadOnlyList<string> Log)> Export(string source)
    {
        var plan = new ExportPlan
        {
            Manifest = new PackageManifest { ProgramName = "Test App" },
            Sources = [new SourceItem(KnownRoot.Documents, source, Path.GetFileName(source), FileKind.Document)],
        };
        var package = Path.Combine(_work.FullName, "package");
        using var log = new OperationLog(null);
        var results = await new JobQueue<int>(1).RunAsync([new JobItem<int>("Test App", 1, 0)],
            (_, ctx) => PackageWriter.WriteAsync(plan, package, ctx, log), null, CancellationToken.None);
        Assert.True(results[0].Error is null, results[0].Error);
        return (plan, [.. ManifestStore.Load(package).Files.Select(f => f.TargetPath).Order(StringComparer.Ordinal)], log.Lines);
    }

    private void Junction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        _links.Add(link);
    }
}
