using PCMover.Core.Model;
using PCMover.Core.Safety;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>
/// Some programs live in an AppData folder the import refuses as install folder (OneDrive). The export must not pack such
/// a folder, otherwise the whole package is refused. Nothing is written; the folders need not exist.
/// </summary>
public class SharedInstallFolderTests
{
    [Theory]
    [InlineData(@"Microsoft\PCMoverTest\1.0", false)]
    [InlineData(@"Microsoft\WinGet\Packages\PCMoverTest", true)]
    [InlineData(@"Programs\PCMoverTest", true)]
    public void TheExportPacksOnlyAnInstallFolderTheImportTakes(string folder, bool packed)
    {
        var program = new ProgramInfo
        {
            Name = "PCMover Shared Test",
            WingetId = "PCMover.Test",
            InstallLocation = Path.Combine(WindowsRoots.Resolve(KnownRoot.LocalAppData), folder),
            InstallLocationExists = true,
        };

        var plan = new WindowsExporter([], []).BuildPlan(program);

        Assert.Equal(packed ? KnownRoot.LocalAppData : null, plan.Manifest.InstallRoot);
        Assert.Equal(packed, plan.Sources.Any(s => s.Kind == FileKind.Program));
        Assert.Null(PackageRules.CheckInstallFolder(plan.Manifest, WindowsRoots.Resolve));
    }

    [Fact]
    public void ProgramsOfThisPcInASharedFolderAreNotOfferedAsACopy()
    {
        // Without winget, so a copy of the folder is the only way. Reads the installed programs only.
        foreach (var program in ProgramScanner.Scan([], []).Where(p => p.InstallLocationExists && p.Rating != Portability.Red))
        {
            var (root, relative, _) = WindowsRoots.Split(program.InstallLocation!);
            var problem = PackageRules.CheckInstallFolder(new PackageManifest { InstallRoot = root, InstallRelativePath = relative }, WindowsRoots.Resolve);
            Assert.DoesNotContain("viele Programme teilen", problem ?? "", StringComparison.Ordinal);
        }
    }
}
