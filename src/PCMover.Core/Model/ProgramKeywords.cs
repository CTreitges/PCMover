using System.Text.RegularExpressions;

namespace PCMover.Core.Model;

/// <summary>
/// Names a program's own folders and registry keys usually carry, derived from its display name:
/// "VLC media player" → vlc, "PuTTY release 0.83 (64-bit)" → putty. Used to find AppData, registry and shortcuts.
/// </summary>
public sealed partial class ProgramKeywords
{
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "windows", "google", "adobe", "intel", "nvidia", "amd", "the", "update", "runtime",
        "redistributable", "driver", "tools", "tool", "app", "application", "setup", "free", "pro", "for", "and",
    };

    private ProgramKeywords(IReadOnlyList<string> words, IReadOnlyList<string> fullNames)
    {
        Words = words;
        FullNames = fullNames;
    }

    public IReadOnlyList<string> Words { get; }

    /// <summary>The whole cleaned name, with and without spaces; the first word alone is not enough for a "mention".</summary>
    public IReadOnlyList<string> FullNames { get; }

    public static ProgramKeywords From(string displayName)
    {
        var cleaned = Cleanup(displayName);
        // A name that shrinks to a vendor word ("Microsoft 365" -> "Microsoft") must not claim the vendor's
        // whole folder, registry key or shortcuts.
        if (Generic.Contains(cleaned) || Generic.Contains(cleaned.Replace(" ", "")))
        {
            return new ProgramKeywords([], []);
        }
        var words = new List<string>();
        if (cleaned.Length >= 3)
        {
            words.Add(cleaned);
        }
        var first = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (first is { Length: >= 3 } && !first.All(char.IsAsciiDigit) && !Generic.Contains(first) && !words.Contains(first, StringComparer.OrdinalIgnoreCase))
        {
            words.Add(first);
        }
        var noSpaces = cleaned.Replace(" ", "");
        if (noSpaces.Length >= 3 && !words.Contains(noSpaces, StringComparer.OrdinalIgnoreCase))
        {
            words.Add(noSpaces);
        }
        var fullNames = new[] { cleaned, noSpaces }.Where(n => n.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new ProgramKeywords(words, fullNames);
    }

    /// <summary>True if a folder or key name is one of the program's names (exact, case-insensitive).</summary>
    public bool Matches(string name) => Words.Any(w => w.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>True if a shortcut file name mentions the program (e.g. "VLC media player.lnk").</summary>
    public bool MentionedIn(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        return FullNames.Any(w => w.Length >= 4 && stem.Contains(w, StringComparison.OrdinalIgnoreCase))
            || Matches(stem);
    }

    private static string Cleanup(string name)
    {
        var text = Brackets().Replace(name, " ");
        text = VersionLike().Replace(text, " ");
        text = ArchWords().Replace(text, " ");
        return Spaces().Replace(text, " ").Trim(' ', '-', '_', '.');
    }

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")]
    private static partial Regex Brackets();

    // Not at the start: there a number belongs to the name ("7-Zip", "4K Video Downloader").
    [GeneratedRegex(@"(?<!^\s*[\d.]*)(?<![\p{L}+])v?\d+(\.\d+)*[a-z]?(?![\p{L}])", RegexOptions.IgnoreCase)]
    private static partial Regex VersionLike();

    [GeneratedRegex(@"\b(x64|x86|amd64|arm64|64-bit|32-bit|release|version|edition)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ArchWords();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
