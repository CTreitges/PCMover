using System.Text.RegularExpressions;

namespace PCMover.Core.Tests;

/// <summary>
/// The workflows build the file users download. A tag like @v4 can be moved to other code later, a commit cannot, and
/// no job needs more than read access.
/// </summary>
public partial class WorkflowTests
{
    private static readonly string Folder = Path.Combine(RepositoryRoot(), ".github", "workflows");

    public static TheoryData<string> Workflows => [.. Directory.EnumerateFiles(Folder).Select(f => Path.GetFileName(f)!)];

    [Theory]
    [MemberData(nameof(Workflows))]
    public void ActionsAreFixedToACommit(string workflow) =>
        Assert.All(Uses().Matches(Read(workflow)).Select(m => m.Groups[1].Value), action => Assert.Matches("^[^@]+@[0-9a-f]{40}$", action));

    [Theory]
    [MemberData(nameof(Workflows))]
    public void WorkflowMayOnlyRead(string workflow)
    {
        var text = Read(workflow);
        Assert.Contains("\npermissions:\n  contents: read\n\n", text);
        // No job asks for more on its own.
        Assert.Single(Permissions().Matches(text));
    }

    private static string Read(string workflow) => File.ReadAllText(Path.Combine(Folder, workflow)).ReplaceLineEndings("\n");

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "PCMover.sln")))
        {
            folder = folder.Parent ?? throw new InvalidOperationException("PCMover.sln not found above the test folder");
        }
        return folder.FullName;
    }

    [GeneratedRegex(@"^[ \t-]*uses:[ \t]*(\S+)", RegexOptions.Multiline)]
    private static partial Regex Uses();

    [GeneratedRegex(@"^[ \t]*permissions:", RegexOptions.Multiline)]
    private static partial Regex Permissions();
}
