using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>Tools are started from a fixed place, never by a search that a planted file could win.</summary>
public sealed class ToolPathTests : IDisposable
{
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("pcmover-tools-");

    public void Dispose() => _work.Delete(recursive: true);

    [Fact]
    public void WindowsToolsLieInTheWindowsFolder()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.Equal(Path.Combine(windows, "System32", "sc.exe"), SystemTools.ServiceControl, ignoreCase: true);
        Assert.Equal(Path.Combine(windows, "System32", "schtasks.exe"), SystemTools.TaskScheduler, ignoreCase: true);
        Assert.Equal(Path.Combine(windows, "explorer.exe"), SystemTools.Explorer, ignoreCase: true);
        Assert.All([SystemTools.ServiceControl, SystemTools.TaskScheduler, SystemTools.Explorer], tool => Assert.True(File.Exists(tool), tool));
    }

    [Theory]
    [InlineData("where.exe")]
    [InlineData(@"System32\where.exe")]
    [InlineData("C:where.exe")]
    [InlineData(@"\Windows\System32\where.exe")]
    public async Task ToolWithoutAFullPathIsNotStarted(string tool) =>
        await Assert.ThrowsAsync<ArgumentException>(() => ProcessRunner.RunAsync(tool, ["/?"], CancellationToken.None));

    [Fact]
    public async Task ToolWithAFullPathRuns()
    {
        var result = await ProcessRunner.RunAsync(Path.Combine(Environment.SystemDirectory, "where.exe"), ["/?"], CancellationToken.None);
        Assert.NotEqual("", result.Output);
    }

    [Fact]
    public void WingetInAnyPathFolderIsNotTaken()
    {
        var planted = Winget("Tools");
        Assert.Null(WingetClient.FindExecutable($"{planted};\"{planted}\"", Folder("Local"), Folder("Program Files")));
    }

    [Fact]
    public void WingetOfTheUserIsTakenWhateverThePathNames()
    {
        var planted = Winget("Tools");
        var alias = Winget(@"Local\Microsoft\WindowsApps");
        Assert.Equal(Path.Combine(alias, "winget.exe"), WingetClient.FindExecutable(planted, Folder("Local"), Folder("Program Files")));
    }

    // Without the alias of the user (winget for all users on a server) the PATH names the package folder.
    [Theory]
    [InlineData(@"Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.29.380.0_x64__8wekyb3d8bbwe", true)]
    [InlineData(@"Program Files\WindowsApps\Other.App_1.0.0.0_x64__8wekyb3d8bbwe", false)]
    [InlineData(@"Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.29.380.0_x64__abcdefghijklm", false)]
    [InlineData(@"Program Files\WindowsApps\Microsoft.DesktopAppInstaller_1.29.380.0_x64__8wekyb3d8bbwe\sub", false)]
    [InlineData(@"Program Files\Microsoft.DesktopAppInstaller_1.29.380.0_x64__8wekyb3d8bbwe", false)]
    [InlineData(@"Tools\WindowsApps\Microsoft.DesktopAppInstaller_1.29.380.0_x64__8wekyb3d8bbwe", false)]
    public void WingetForAllUsersIsFoundInItsPackageFolderOnly(string folder, bool found)
    {
        var winget = Winget(folder);
        Assert.Equal(found ? Path.Combine(winget, "winget.exe") : null, WingetClient.FindExecutable($@"C:\Nowhere;{winget}\", Folder("Local"), Folder("Program Files")));
    }

    private string Folder(string name) => Path.Combine(_work.FullName, name);

    /// <summary>Puts an empty winget.exe into a folder of the test and returns the folder.</summary>
    private string Winget(string folder)
    {
        var path = Directory.CreateDirectory(Folder(folder)).FullName;
        File.WriteAllBytes(Path.Combine(path, "winget.exe"), []);
        return path;
    }
}
