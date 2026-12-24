using System.Globalization;

namespace PCMover.Core.Safety;

/// <summary>
/// Text from a package in the report, the log or a message. A line break or a character that turns the reading direction
/// around could fake a line there. Hidden are control and format characters and the line separators of Unicode.
/// </summary>
public static class ReportText
{
    public static bool HasHidden(string text) => text.Any(IsHidden);

    /// <summary>A whole line: every hidden character becomes a question mark, so that one sees that there was something.</summary>
    public static string OneLine(string text) => string.Concat(text.Select(c => IsHidden(c) ? '?' : c));

    public static string WithoutHidden(string text) => string.Concat(text.Where(c => !IsHidden(c)));

    /// <summary>A name inside a line: only visible characters, not more than a line can show (the longest SID of a service has 62).</summary>
    public static string Printable(string text)
    {
        var visible = WithoutHidden(text);
        return visible.Length > 80 ? visible[..80] + "…" : visible;
    }

    private static bool IsHidden(char c) =>
        char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
