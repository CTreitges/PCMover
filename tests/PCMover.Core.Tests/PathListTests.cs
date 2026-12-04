using PCMover.Core.Model;

namespace PCMover.Core.Tests;

public class PathListTests
{
    // Stands in for Environment.ExpandEnvironmentVariables on Windows.
    private static string Expand(string entry) => entry.Replace("%SystemRoot%", @"C:\Windows", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void KeepsExistingTextUnexpandedAndAppends()
    {
        const string raw = @"%SystemRoot%\system32;%PCMOVER_X%\bin;C:\Tools";

        var (result, added) = PathList.Append(raw, [@"C:\Program Files\App\bin"], Expand);

        Assert.Equal(raw + @";C:\Program Files\App\bin", result);
        Assert.Equal(1, added);
    }

    [Fact]
    public void FolderAlreadyPresentAfterExpansionIsNotAddedAgain()
    {
        const string raw = @"%SystemRoot%\system32\;""C:\Tools""";

        var (result, added) = PathList.Append(raw, [@"C:\Windows\System32", @"C:\Tools\"], Expand);

        Assert.Equal(raw, result);
        Assert.Equal(0, added);
    }

    [Theory]
    [InlineData("", @"C:\A;C:\B")]
    [InlineData(@"C:\X;", @"C:\X;C:\A;C:\B")]
    [InlineData(@"C:\X", @"C:\X;C:\A;C:\B")]
    public void SeparatorOnlyWhereNeeded(string raw, string expected)
    {
        var (result, added) = PathList.Append(raw, [@"C:\A", @"C:\B", @"c:\a"], Expand);

        Assert.Equal(expected, result);
        Assert.Equal(2, added);
    }
}
