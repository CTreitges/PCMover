using System.Globalization;

namespace PCMover.Core.Safety;

/// <summary>Text from a package in the report: it must not break a line or turn its reading direction around.</summary>
public static class ReportText
{
    public static bool HasHidden(string text) => text.Any(IsHidden);

    /// <summary>Only visible characters, and not more than a line can show (the longest SID of a service has 62).</summary>
    public static string Printable(string text)
    {
        var visible = string.Concat(text.Where(c => !IsHidden(c)));
        return visible.Length > 80 ? visible[..80] + "…" : visible;
    }

    private static bool IsHidden(char c) =>
        char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
