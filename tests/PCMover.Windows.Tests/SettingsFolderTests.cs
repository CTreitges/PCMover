using PCMover.Core.Model;
using PCMover.Core.Safety;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>The export takes settings only from folders the import writes to; otherwise they are packed for nothing.</summary>
public sealed class SettingsFolderTests : IDisposable
{
    private readonly DirectoryInfo _appData = Directory.CreateTempSubdirectory("pcmover-appdata-");

    public void Dispose() => _appData.Delete(recursive: true);

    [Theory]
    [InlineData("Test App", "TestApp", true)]
    [InlineData("Test App", @"Vendor\TestApp", true)]
    [InlineData("Test App", @"Microsoft\TestApp", false)]
    [InlineData("Test App", @"Programs\TestApp", false)]
    [InlineData("Test App", @"packages\TestApp", false)]
    [InlineData("Test App", @"Temp\TestApp", false)]
    [InlineData("Programs", "Programs", false)]
    [InlineData("Packages", @"Discord\packages", false)]
    [InlineData("Test App", @"Vendor\Sub\TestApp", false)]
    [InlineData("Test App", @"Classes\TestApp", true)]
    public void ExportAndImportAgreeOnTheFolder(string program, string folder, bool settings)
    {
        var full = Directory.CreateDirectory(Path.Combine(_appData.FullName, folder)).FullName;
        var manifest = new PackageManifest { ProgramName = program };
        var file = new PackageFile { Root = KnownRoot.LocalAppData, TargetPath = folder + @"\config.ini", Kind = FileKind.Settings };

        Assert.Equal(settings ? [full] : [], WindowsExporter.MatchingFolders(_appData.FullName, ProgramKeywords.From(program), appData: true));
        Assert.Equal(settings, PackageRules.BlockedPlace(manifest, file, _ => _appData.FullName) is null);
    }

    [Theory]
    [InlineData("Test App", "TestApp", true)]
    [InlineData("PowerShell 7-x64", "PowerShell", true)]
    [InlineData("Windows PowerShell", "WindowsPowerShell", false)]
    [InlineData("Test App", @"Vendor\TestApp", false)]
    public void ExportAndImportAgreeOnTheDocumentsFolder(string program, string folder, bool documents)
    {
        var full = Directory.CreateDirectory(Path.Combine(_appData.FullName, folder)).FullName;
        var file = new PackageFile { Root = KnownRoot.Documents, TargetPath = folder + @"\profile.ps1", Kind = FileKind.Document };

        Assert.Equal(documents ? [full] : [], WindowsExporter.MatchingFolders(_appData.FullName, ProgramKeywords.From(program), appData: false));
        Assert.Equal(documents, PackageRules.BlockedPlace(new PackageManifest { ProgramName = program }, file, _ => _appData.FullName) is null);
    }
}
