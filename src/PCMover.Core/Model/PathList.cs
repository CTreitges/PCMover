namespace PCMover.Core.Model;

/// <summary>
/// Extends a PATH value as the registry stores it (raw text, %VAR% unexpanded). Existing text stays byte-identical in
/// front; new folders are appended only if no existing entry already points there after expansion.
/// </summary>
public static class PathList
{
    public static (string Raw, int Added) Append(string raw, IEnumerable<string> folders, Func<string, string> expand)
    {
        var known = raw.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(e => Normalize(expand(e))).ToList();
        var added = new List<string>();
        foreach (var folder in folders)
        {
            var normalized = Normalize(folder);
            if (!known.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                known.Add(normalized);
                added.Add(folder);
            }
        }
        if (added.Count == 0)
        {
            return (raw, 0);
        }
        var separator = raw.Length == 0 || raw.EndsWith(';') ? "" : ";";
        return (raw + separator + string.Join(';', added), added.Count);
    }

    private static string Normalize(string entry) => entry.Trim().Trim('"').TrimEnd('\\', '/');
}
