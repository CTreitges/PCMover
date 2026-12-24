using Microsoft.Win32;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>What the import makes of the PATH entries of a package. The PATH is one of the test, the real one stays as it is.</summary>
public sealed class SystemPathNoteTests : IDisposable
{
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("pcmover-pathnote-");
    private readonly Dictionary<EnvironmentVariableTarget, string> _path = new()
    {
        [EnvironmentVariableTarget.Machine] = @"C:\Windows",
        [EnvironmentVariableTarget.User] = @"C:\Mine",
    };

    public void Dispose() => _work.Delete(recursive: true);

    [Theory]
    [InlineData(KnownRoot.SystemDrive, "Machine", true)]
    [InlineData(KnownRoot.SystemDrive, "User", false)]
    [InlineData(KnownRoot.ProgramFiles, "Machine", false)]
    public void AFolderEveryUserCanChangeInTheSystemPathIsNamed(KnownRoot root, string scope, bool named)
    {
        var install = Path.Combine(WindowsRoots.Resolve(root), "PCMoverTest");

        var notes = Add(install, root, scope);

        Assert.EndsWith($@";{install}\bin", _path[Enum.Parse<EnvironmentVariableTarget>(scope)], StringComparison.Ordinal);
        Assert.Equal(named, notes.Any(n => n.StartsWith("System-PATH ergänzt", StringComparison.Ordinal) && n.Contains(install, StringComparison.Ordinal)));
    }

    [Fact]
    public void TheBackupIsNamedAfterThePathAndNotByThePackage()
    {
        Add(Path.Combine(WindowsRoots.Resolve(KnownRoot.ProgramFiles), "PCMoverTest"), KnownRoot.ProgramFiles, "User", @"x\..\..\outside", "Other");

        // One backup for the one PATH, taken before the first change.
        var file = Assert.Single(_work.GetFiles("*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(_work.FullName, "backup", "PATH_User_vorher.txt"), file.FullName);
        Assert.Equal(@"C:\Mine", File.ReadAllText(file.FullName));
    }

    private List<string> Add(string install, KnownRoot root, params string[] scopes)
    {
        var manifest = new PackageManifest
        {
            ProgramName = "PathTest",
            InstallRoot = root,
            InstallRelativePath = "PCMoverTest",
            PathEntries = [.. scopes.Select((scope, index) => new PathEntry { Scope = scope, RelativeToInstall = index == 0 ? "bin" : "bin" + index })],
        };
        var notes = new List<string>();
        using var log = new OperationLog(null);
        WindowsImporter.AddPathEntries(manifest, install, Path.Combine(_work.FullName, "backup"), isAdmin: true, log, notes,
            target => (_path[target], RegistryValueKind.ExpandString), (target, value, _) => _path[target] = value);
        return notes;
    }
}
