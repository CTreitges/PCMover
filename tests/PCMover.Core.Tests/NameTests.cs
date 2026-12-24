using PCMover.Core.Model;

namespace PCMover.Core.Tests;

public class ProgramKeywordsTests
{
    [Theory]
    [InlineData("VLC media player", "vlc")]
    [InlineData("PuTTY release 0.83 (64-bit)", "PuTTY")]
    [InlineData("WinMerge 2.16.44.0 x64", "WinMerge")]
    [InlineData("Notepad++ (64-bit x64)", "Notepad++")]
    [InlineData("PCMover Test App", "PCMoverTestApp")]
    [InlineData("PCMover Test App", "PCMover Test App")]
    // A number at the start is part of the name, not a version.
    [InlineData("7-Zip 24.08 (x64)", "7-Zip")]
    [InlineData("7-Zip", "7-Zip")]
    // The numbers of "x64" and "x86" are no version, neither are those at the end of a word.
    [InlineData("Foo Bar 7-x64", "Foo Bar")]
    [InlineData("Foo Bar 2.16.44.0 x64", "FooBar")]
    [InlineData("Foo Bar x86 1.2", "Foo Bar")]
    [InlineData("Foo Bar arm64", "Foo Bar")]
    [InlineData("Foo10 Version 2.1.0", "Foo10")]
    [InlineData("4K Video Downloader+", "4K Video Downloader+")]
    [InlineData("360 Total Security 11.0", "360 Total Security")]
    [InlineData("3uTools(x64) 3.10", "3uTools")]
    [InlineData("1Password", "1Password")]
    [InlineData("  7-Zip 24.08", "7-Zip")]
    [InlineData("(x64) 7-Zip 24.08", "7-Zip")]
    [InlineData("7-Zip 9.20", "7-Zip")]
    // A version with a dot or a "v" is none of the name, also at the start.
    [InlineData("12.0 Foo", "Foo")]
    [InlineData("v2.0 Foo", "Foo")]
    [InlineData("v2 Foo", "Foo")]
    [InlineData("24.12.2026 Foo", "Foo")]
    public void FindsOwnFolderNames(string displayName, string folder) =>
        Assert.True(ProgramKeywords.From(displayName).Matches(folder), string.Join(",", ProgramKeywords.From(displayName).Words));

    [Theory]
    [InlineData("Microsoft Visual C++ 2015-2022 Redistributable (x64)", "Microsoft")]
    [InlineData("VLC media player", "VideoLAN")]
    [InlineData("Foo10 Version 2.1.0", "Foo1")]
    [InlineData("Foo Bar x64", "Foo Bar x6")]
    // Without "x64" only a vendor or a general word is left.
    [InlineData("Microsoft x64", "Microsoft")]
    [InlineData("Runtime x64 14.51", "Runtime")]
    [InlineData("Notepad++ (64-bit x64)", "Notepad")]
    [InlineData("7-Zip 24.08 (x64)", "Zip")]
    // A first word of digits only names no program.
    [InlineData("360 Total Security 11.0", "360")]
    [InlineData("2007 Microsoft Office", "2007")]
    [InlineData("2024-12 Foo", "2024-")]
    // Other programs keep folders named after their version ("GIMP\2.10").
    [InlineData("5.1 Surround Tool", "5.1")]
    [InlineData("2.10 Foo", "2.10")]
    [InlineData("16.0", "16.0")]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("2048", "2048")]
    [InlineData("2024a Foo", "2024a")]
    [InlineData("2024 a", "2024a")]
    // A version behind the name still goes, also a year.
    [InlineData("Foo 2024", "Foo 2024")]
    // A name that shrinks to a vendor word must not claim the vendor's whole folder.
    [InlineData("Microsoft 365", "Microsoft")]
    [InlineData("Microsoft 365 - de-de", "Microsoft")]
    [InlineData("Microsoft 365 Apps for enterprise - de-de", "Microsoft")]
    [InlineData("Google", "Google")]
    [InlineData("Adobe", "Adobe")]
    [InlineData("Adobe (64-bit)", "Adobe")]
    public void DoesNotMatchForeignFolders(string displayName, string folder) =>
        Assert.False(ProgramKeywords.From(displayName).Matches(folder));

    [Fact]
    public void VendorOnlyNameMentionsNoShortcut() =>
        Assert.False(ProgramKeywords.From("Microsoft 365").MentionedIn("Microsoft Edge.lnk"));

    [Fact]
    public void LongerNameAfterVendorStillMatches() =>
        Assert.True(ProgramKeywords.From("Microsoft 365 Apps for enterprise - de-de").Matches("Microsoft Apps for enterprise - de-de"));

    [Fact]
    public void ShortcutNamesAreMatched()
    {
        var keywords = ProgramKeywords.From("VLC media player");
        Assert.True(keywords.MentionedIn("VLC media player.lnk"));
        Assert.False(keywords.MentionedIn("Notepad++.lnk"));
    }

    [Theory]
    [InlineData("PowerShell 7-x64", "PowerShell 7 (x64).lnk", true)]
    [InlineData("PowerShell 7-x64", "Windows PowerShell.lnk", false)]
    [InlineData("PowerShell 7-x64", "Developer PowerShell for VS.lnk", false)]
    [InlineData("VLC media player", "Start VLC media player.lnk", true)]
    public void ANameOfOneWordMustStandAtTheStart(string program, string shortcut, bool mentioned) =>
        Assert.Equal(mentioned, ProgramKeywords.From(program).MentionedIn(shortcut));

    [Fact]
    public void SharedFirstWordIsNoMention()
    {
        var keywords = ProgramKeywords.From("PCMover Test App");
        Assert.False(keywords.MentionedIn("PCMover Test Service.lnk"));
        Assert.False(keywords.MentionedIn("PCMoverTestTask.x"));
        Assert.True(keywords.MentionedIn("PCMover Test App.lnk"));
    }
}

public class WingetListParserTests
{
    private const string German = "\r   - \r   \\ \r" + """
        Name                                Id                         Version      Verfügbar  Quelle
        -----------------------------------------------------------------------------------------------
        Notepad++ (64-bit x64)              Notepad++.Notepad++        8.8.1                   winget
        VLC media player                    VideoLAN.VLC               3.0.21                  winget
        PuTTY release 0.83 (64-bit)         PuTTY.PuTTY                0.83.0.0     0.84.0.0   winget
        WinMerge 2.16.44.0 x64              WinMerge.WinMerge          2.16.44.0               winget
        Microsoft Visual C++ 2015-2022 Red… Microsoft.VCRedist.2015+.… 14.40.33810.0           winget
        """;

    [Fact]
    public void ParsesColumnsFromHeader()
    {
        var entries = WingetListParser.Parse(German);
        Assert.Equal(4, entries.Count); // the truncated ID is dropped
        Assert.Equal("PuTTY.PuTTY", WingetListParser.FindId(entries, "PuTTY release 0.83 (64-bit)"));
        Assert.Equal("VideoLAN.VLC", WingetListParser.FindId(entries, "VLC media player"));
        Assert.Null(WingetListParser.FindId(entries, "Git"));
    }

    // The scan leaves such characters out of the name. winget counts most of them as one column, so the row keeps its
    // columns; one that it counts as none (a joiner) makes the row longer.
    [Theory]
    [InlineData("\u200E\u202A\u202C", true)]
    [InlineData("\u200D", false)]
    public void HiddenCharactersInANameNeitherHideTheProgramNorCutItsId(string marks, bool oneColumnEach)
    {
        var room = new string(' ', oneColumnEach ? marks.Length : 0);
        var output = German.Replace($"VLC media player{room}", $"VLC{marks} media player", StringComparison.Ordinal)
            .Replace($"Notepad++ (64-bit x64){room}", $"{marks}Notepad++ (64-bit x64)", StringComparison.Ordinal);

        var entries = WingetListParser.Parse(output);

        Assert.Equal("VideoLAN.VLC", WingetListParser.FindId(entries, "VLC media player"));
        Assert.Equal("Notepad++.Notepad++", WingetListParser.FindId(entries, "Notepad++ (64-bit x64)"));
    }

    [Fact]
    public void TruncatedNamesMatchByPrefix()
    {
        var entries = new[] { new WingetEntry("Microsoft Visual Studio Code (Us…", "Microsoft.VisualStudioCode") };
        Assert.Equal("Microsoft.VisualStudioCode", WingetListParser.FindId(entries, "Microsoft Visual Studio Code (User)"));
    }

    [Fact]
    public void EmptyOrBrokenOutputGivesNothing()
    {
        Assert.Empty(WingetListParser.Parse(""));
        Assert.Empty(WingetListParser.Parse("Es wurde kein installiertes Paket gefunden."));
    }
}
