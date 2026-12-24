using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Safety;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>
/// Some programs live in a folder the import refuses as install folder (OneDrive, PowerShell in ProgramData\Package Cache).
/// The export must not pack such a folder, otherwise the whole package is refused. The folders need not exist.
/// </summary>
public class SharedInstallFolderTests
{
    [Theory]
    [InlineData(@"%LOCALAPPDATA%\Microsoft\PCMoverTest\1.0", false)]
    [InlineData(@"%LOCALAPPDATA%\Microsoft\WinGet\Packages\PCMoverTest", true)]
    [InlineData(@"%LOCALAPPDATA%\Programs\PCMoverTest", true)]
    [InlineData(@"%ProgramData%\Package Cache\PCMoverTest", false)]
    [InlineData(@"%USERPROFILE%\scoop\apps\PCMoverTest", false)]
    [InlineData(@"%SystemDrive%\PCMoverTest", true)]
    [InlineData(@"%ProgramFiles%\WindowsPowerShell\Modules\PCMoverTest", false)]
    public void TheExportPacksOnlyAnInstallFolderTheImportTakes(string folder, bool packed)
    {
        var program = new ProgramInfo
        {
            Name = "PCMover Shared Test",
            WingetId = "PCMover.Test",
            InstallLocation = Environment.ExpandEnvironmentVariables(folder),
            InstallLocationExists = true,
        };

        var plan = new WindowsExporter([], []).BuildPlan(program);

        Assert.Equal(packed, plan.Manifest.InstallRoot is not null);
        Assert.Equal(packed, plan.Sources.Any(s => s.Kind == FileKind.Program));
        Assert.Null(PackageRules.CheckInstallFolder(plan.Manifest, WindowsRoots.Resolve));
    }

    [Fact]
    public void ProgramsOfThisPcAreOnlyOfferedWithAFolderTheImportTakes()
    {
        // Without winget, so a copy of the folder is the only way. Reads the installed programs only.
        foreach (var program in ProgramScanner.Scan([], []).Where(p => p.InstallLocationExists && p.Rating != Portability.Red))
        {
            var (root, relative, _) = WindowsRoots.Split(program.InstallLocation!);
            Assert.Null(PackageRules.CheckInstallFolder(new PackageManifest { InstallRoot = root, InstallRelativePath = relative }, WindowsRoots.Resolve));
        }
    }

    [Theory]
    [InlineData(ConflictChoice.Replace, true)]
    [InlineData(ConflictChoice.SettingsOnly, false)]
    public async Task WithoutWingetTheReportSaysThatTheProgramIsMissing(ConflictChoice choice, bool named)
    {
        var work = Directory.CreateTempSubdirectory("pcmover-nofolder-");
        try
        {
            var package = Path.Combine(work.FullName, "pkg");
            var plan = new ExportPlan { Manifest = new PackageManifest { ProgramName = "PCMover Shared Test", WingetId = "PCMover.Test" }, Registry = new RegistryDump() };
            var options = new ImportOptions
            {
                BackupRoot = Path.Combine(work.FullName, "backup"),
                UseWinget = false,
                // Installed, so that the choice is asked for.
                InstalledPrograms = [new ProgramInfo { Name = "PCMover Shared Test" }],
                ResolveConflict = _ => Task.FromResult(choice),
            };
            ImportOutcome? outcome = null;
            using var log = new OperationLog(null);
            var results = await new JobQueue<int>(1).RunAsync([new JobItem<int>("Test", 1, 0)], async (_, ctx) =>
            {
                await PackageWriter.WriteAsync(plan, package, ctx, log);
                outcome = await WindowsImporter.ImportAsync(package, options, ctx, log);
            }, null, CancellationToken.None);

            Assert.True(results[0].Error is null, results[0].Error);
            Assert.Equal(named, outcome!.Notes.Any(n => n.StartsWith("Programmdateien nicht übertragen", StringComparison.Ordinal)));
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }
}
