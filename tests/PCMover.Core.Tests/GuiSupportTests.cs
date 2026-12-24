using PCMover.Core.Jobs;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Presentation;
using PCMover.Core.Progress;

namespace PCMover.Core.Tests;

public class ProgressTextTests
{
    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(42.37, 424)]
    [InlineData(99.96, 1000)]
    [InlineData(100, 1000)]
    [InlineData(130, 1000)]
    public void BarValueIsClampedTenthsOfAPercent(double percent, int expected) =>
        Assert.Equal(expected, ProgressText.BarValue(percent));

    [Fact]
    public void RunningJobShowsPhasePercentAndRest()
    {
        var job = new JobProgress("VLC", JobState.Running, "Dateien kopieren", 42.9, 0, 0, TimeSpan.FromSeconds(95), null);
        Assert.Equal("Dateien kopieren · 42 % · noch 1:35 min", ProgressText.Job(job));
    }

    [Theory]
    [InlineData(JobState.Waiting, null, "Wartet")]
    [InlineData(JobState.Completed, null, "Fertig")]
    [InlineData(JobState.Canceled, null, "Abgebrochen")]
    [InlineData(JobState.Failed, "Zugriff verweigert", "Fehler: Zugriff verweigert")]
    [InlineData(JobState.Failed, null, "Fehler: unbekannt")]
    public void EndStatesHaveFixedTexts(JobState state, string? error, string expected) =>
        Assert.Equal(expected, ProgressText.Job(new JobProgress("X", state, "egal", 100, 0, 0, null, error)));

    [Fact]
    public void OverallShowsCountsAndEndsWithoutRest()
    {
        var running = new QueueProgress(55.5, TimeSpan.FromMinutes(61), 2, 1, 4, []);
        Assert.Equal("55 % · 1 von 4 fertig, 2 laufen · noch 1:01:00 h", ProgressText.Overall(running));
        var done = new QueueProgress(100, TimeSpan.Zero, 0, 4, 4, []);
        Assert.Equal("100 % · 4 von 4 fertig", ProgressText.Overall(done));
    }

    [Fact]
    public void PercentIsNeverRoundedUpToHundredBeforeTheEnd() =>
        Assert.StartsWith("99 %", ProgressText.Overall(new QueueProgress(99.9, null, 1, 3, 4, [])));

    [Theory]
    [InlineData(0, "–")]
    [InlineData(10, "1 KB")]
    [InlineData(5 * 1024 * 1024 + 512 * 1024, "5,5 MB")]
    [InlineData(3L * 1024 * 1024 * 1024, "3,00 GB")]
    public void SizesAreGerman(long bytes, string expected) => Assert.Equal(expected, ProgressText.Size(bytes));
}

public class SplitLayoutTests
{
    [Theory]
    [InlineData(1000, 550, 550)]
    [InlineData(1000, 10, 25)]
    [InlineData(1000, 990, 971)]
    public void DistanceStaysWithinThePanelLimits(int size, int wanted, int expected) =>
        Assert.Equal(expected, SplitLayout.Distance(size, wanted, panel1Min: 25, panel2Min: 25, splitterWidth: 4));

    [Theory]
    [InlineData(40)]
    [InlineData(0)]
    public void TooSmallContainerIsLeftAlone(int size) =>
        // Regression: the import split set Max(Panel1MinSize, 55 %) = 25 for width 40, above the allowed 11 → WinForms throws.
        Assert.Null(SplitLayout.Distance(size, size * 11 / 20, panel1Min: 25, panel2Min: 25, splitterWidth: 4));
}

public class ProgramFilterTests
{
    private static ProgramInfo P(string name, Portability rating, bool folder) =>
        new() { Name = name, Rating = rating, InstallLocationExists = folder };

    private static readonly ProgramInfo[] Programs =
    [
        P("Zeta", Portability.Green, true),
        P(".NET Runtime", Portability.Red, false),
        P("Treiber-Tool", Portability.Red, true),
        P("alpha", Portability.Yellow, true),
        P("Beta", Portability.Green, false),
    ];

    [Fact]
    public void HidesRedWithoutFolderAndSortsByLightThenName() =>
        Assert.Equal(["Beta", "Zeta", "alpha", "Treiber-Tool"], ProgramFilter.Visible(Programs, showAll: false).Select(p => p.Name));

    [Fact]
    public void ShowAllShowsEverything() =>
        Assert.Equal(5, ProgramFilter.Visible(Programs, showAll: true).Count);

    [Fact]
    public void RedIsNeverExportable()
    {
        Assert.False(ProgramFilter.CanExport(Programs[2]));
        Assert.True(ProgramFilter.CanExport(Programs[3]));
    }
}

public class SerialPromptTests
{
    [Fact]
    public async Task ParallelCallersAreAskedOneAtATime()
    {
        var open = 0;
        var maxOpen = 0;
        var ask = SerialPrompt.Wrap<int, int>(async n =>
        {
            var now = Interlocked.Increment(ref open);
            maxOpen = Math.Max(maxOpen, now);
            await Task.Delay(10);
            Interlocked.Decrement(ref open);
            return n * 2;
        });
        var answers = await Task.WhenAll(Enumerable.Range(1, 8).Select(i => Task.Run(() => ask(i))));
        Assert.Equal(1, maxOpen);
        Assert.Equal(Enumerable.Range(1, 8).Select(i => i * 2), answers);
    }

    [Fact]
    public async Task AFailedQuestionDoesNotBlockTheNext()
    {
        var ask = SerialPrompt.Wrap<int, int>(n => n == 1 ? throw new InvalidOperationException("Dialog zu") : Task.FromResult(n));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ask(1));
        Assert.Equal(2, await ask(2).WaitAsync(TimeSpan.FromSeconds(5)));
    }
}

public class AdminNeedsTests
{
    private static PackageManifest UserOnly() => new()
    {
        InstallRoot = KnownRoot.LocalAppData,
        InstallRelativePath = @"Programs\Foo",
        Files = [new PackageFile { Root = KnownRoot.LocalAppData, TargetPath = @"Programs\Foo\a.exe" }],
    };

    [Fact]
    public void UserOnlyPackageNeedsNoAdmin() =>
        Assert.Empty(AdminNeeds.Parts(UserOnly(), ConflictChoice.Install, EmptyPc.Resolve, [@"HKCU\Software\Foo", @"HKEY_CURRENT_USER\Software\Foo"]));

    [Fact]
    public void NamesEveryMachinePart()
    {
        var m = UserOnly();
        m.Files.Add(new PackageFile { Root = KnownRoot.CommonStartMenu, TargetPath = @"Programs\Foo.lnk", Kind = FileKind.Shortcut });
        m.Services.Add(new ServiceEntry { Name = "FooSvc" });
        m.ScheduledTasks.Add(new TaskEntry { Name = "FooTask" });
        m.PathEntries.Add(new PathEntry { Scope = "Machine" });
        Assert.Equal(
            ["Programme-Ordner und gemeinsame Verknüpfungen", "Registry für alle Benutzer (HKLM)", "Dienste", "geplante Aufgaben", "System-PATH"],
            AdminNeeds.Parts(m, ConflictChoice.Replace, EmptyPc.Resolve, [@"HKEY_LOCAL_MACHINE\Software\Foo"]));
    }

    [Theory]
    [InlineData(KnownRoot.CommonStartMenu, @"Programs\Startup\start.cmd", FileKind.Shortcut)]
    [InlineData(KnownRoot.CommonDesktop, "readme.txt", FileKind.Document)]
    [InlineData(KnownRoot.ProgramFiles, @"Foo\config.ini", FileKind.Settings)]
    public void FileTheImportLeavesOutNeedsNoAdmin(KnownRoot root, string targetPath, FileKind kind)
    {
        var m = UserOnly();
        m.Files.Add(new PackageFile { Root = root, TargetPath = targetPath, Kind = kind });
        Assert.Empty(AdminNeeds.Parts(m, ConflictChoice.Install, EmptyPc.Resolve, []));
    }

    [Fact]
    public void FolderOnlyAnAdminMaySeeNeedsAdmin()
    {
        // The rules look at the folders of this PC; this must not stop the question before the import.
        var m = UserOnly();
        m.Files.Add(new PackageFile { Root = KnownRoot.CommonDesktop, TargetPath = "Foo.lnk", Kind = FileKind.Shortcut });
        Assert.Single(AdminNeeds.Parts(m, ConflictChoice.Install, _ => throw new UnauthorizedAccessException(), []));
    }

    [Fact]
    public void UserPathEntryNeedsNoAdmin()
    {
        var m = UserOnly();
        m.PathEntries.Add(new PathEntry { Scope = "User" });
        Assert.Empty(AdminNeeds.Parts(m, ConflictChoice.Install, EmptyPc.Resolve, []));
    }

    [Theory]
    [InlineData(ConflictChoice.SettingsOnly)]
    [InlineData(ConflictChoice.Skip)]
    public void SettingsOnlyAndSkipNeverNeedAdmin(ConflictChoice choice)
    {
        var m = UserOnly();
        m.Services.Add(new ServiceEntry { Name = "FooSvc" });
        Assert.Empty(AdminNeeds.Parts(m, choice, EmptyPc.Resolve, [@"HKLM\Software\Foo"]));
    }
}

public sealed class PackageFinderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("pcmover-finder-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Package(string folder, string manifestJson)
    {
        var dir = Path.Combine(_root, folder);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, ManifestStore.ManifestFileName), manifestJson);
        return dir;
    }

    [Fact]
    public void FindsSubfolderPackagesWithTheirManifestNames()
    {
        Package("b", """{ "programName": "VLC media player" }""");
        Package("a", """{ "ProgramName": "Alt v2" }""");
        Package("c", "kein json");
        Directory.CreateDirectory(Path.Combine(_root, "leer"));
        var found = PackageFinder.Find(_root);
        Assert.Equal(["Alt v2", "VLC media player", "c"], found.Select(f => f.Name));
        Assert.All(found, f => Assert.True(Directory.Exists(f.Folder)));
    }

    [Fact]
    public void APackageFolderItselfIsOnePackage()
    {
        var dir = Package("VLC", """{ "programName": "VLC media player" }""");
        Assert.Equal([new FoundPackage("VLC media player", dir)], PackageFinder.Find(dir));
    }

    [Fact]
    public void MissingFolderAndEmptyNameAreHandled()
    {
        Assert.Empty(PackageFinder.Find(Path.Combine(_root, "gibt-es-nicht")));
        var dir = Package("Ordnername", """{ "programName": "  " }""");
        Assert.Equal("Ordnername", PackageFinder.Find(dir)[0].Name);
    }

    [Fact]
    public void SizeSumsAllFiles()
    {
        var dir = Package("p", "{}");
        Directory.CreateDirectory(Path.Combine(dir, "files"));
        File.WriteAllBytes(Path.Combine(dir, "files", "x.bin"), new byte[1000]);
        Assert.Equal(1002, PackageFinder.Size(dir));
    }
}
