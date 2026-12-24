using PCMover.Core.Safety;

namespace PCMover.Core.Model;

public sealed record WingetEntry(string Name, string Id);

/// <summary>
/// Reads the table of `winget list --source winget`. Columns are found from the header line above the dashes,
/// so it works in every display language. Truncated names (ending in …) match by prefix.
/// </summary>
public static class WingetListParser
{
    public static List<WingetEntry> Parse(string output)
    {
        // winget draws a spinner with \r before the table; keep what follows the last \r of each line.
        var lines = output.Replace("\r\n", "\n").Split('\n').Select(l => l[(l.LastIndexOf('\r') + 1)..]).ToList();
        var dashIndex = lines.FindIndex(l => l.Length > 10 && l.Trim().All(c => c == '-'));
        if (dashIndex < 1)
        {
            return [];
        }
        var header = lines[dashIndex - 1];
        var starts = new List<int>();
        for (var i = 0; i < header.Length; i++)
        {
            if (header[i] != ' ' && (i == 0 || header[i - 1] == ' '))
            {
                starts.Add(i);
            }
        }
        if (starts.Count < 2)
        {
            return [];
        }
        var result = new List<WingetEntry>();
        foreach (var line in lines.Skip(dashIndex + 1))
        {
            if (line.Length <= starts[1])
            {
                continue;
            }
            // Hidden characters go, as in the scan of the programs, but only after the cut: winget counts most of them as one
            // column (each group of characters is at least one wide) and some as none.
            var name = ReportText.WithoutHidden(line[..starts[1]]).Trim();
            // An ID never contains spaces, so it ends at the first one, even if the name pushed the columns.
            var id = ReportText.WithoutHidden(line[starts[1]..]).Trim();
            var space = id.IndexOf(' ');
            if (space > 0)
            {
                id = id[..space];
            }
            if (name.Length > 0 && id.Length > 0 && !id.EndsWith('…') && id.Contains('.'))
            {
                result.Add(new WingetEntry(name, id));
            }
        }
        return result;
    }

    public static string? FindId(IEnumerable<WingetEntry> entries, string displayName)
    {
        foreach (var entry in entries)
        {
            if (entry.Name.Equals(displayName, StringComparison.OrdinalIgnoreCase))
            {
                return entry.Id;
            }
        }
        foreach (var entry in entries)
        {
            if (entry.Name.EndsWith('…') && displayName.StartsWith(entry.Name[..^1], StringComparison.OrdinalIgnoreCase))
            {
                return entry.Id;
            }
        }
        return null;
    }
}
