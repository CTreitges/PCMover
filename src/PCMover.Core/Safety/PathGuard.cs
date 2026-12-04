namespace PCMover.Core.Safety;

/// <summary>
/// Keeps relative paths from a package inside their root folder (threat T2: path escape).
/// Accepts both \ and / as separators, so packages made on Windows are checked the same way in tests on Linux.
/// </summary>
public static class PathGuard
{
    public static bool IsSafeRelative(string relative, out string reason)
    {
        reason = "";
        if (string.IsNullOrEmpty(relative))
        {
            return true;
        }
        if (relative.StartsWith('\\') || relative.StartsWith('/'))
        {
            reason = "absoluter Pfad";
            return false;
        }
        if (relative.Contains(':'))
        {
            reason = "Laufwerksangabe oder Datenstrom im Pfad";
            return false;
        }
        foreach (var segment in relative.Split('\\', '/'))
        {
            if (segment == "..")
            {
                reason = "Pfad verlässt den Zielordner (..)";
                return false;
            }
            if (segment.Length > 0 && segment.Trim().Length == 0)
            {
                reason = "leerer Pfadteil";
                return false;
            }
        }
        if (relative.IndexOfAny(['\0', '<', '>', '"', '|', '?', '*']) >= 0)
        {
            reason = "ungültiges Zeichen im Pfad";
            return false;
        }
        return true;
    }

    /// <summary>Combines root and relative path; throws if the result would leave the root.</summary>
    public static string Resolve(string rootDirectory, string relative)
    {
        if (!IsSafeRelative(relative, out var reason))
        {
            throw new UnsafePackageException($"Unsicherer Pfad „{relative}“: {reason}");
        }
        var root = Path.GetFullPath(rootDirectory);
        var normalized = relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(root, normalized));
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.Equals(root, comparison) && !full.StartsWith(rootWithSeparator, comparison))
        {
            throw new UnsafePackageException($"Unsicherer Pfad „{relative}“: liegt außerhalb von {root}");
        }
        return full;
    }

    /// <summary>Relative path of <paramref name="path"/> below <paramref name="root"/>, or null if it is not below it.</summary>
    public static string? RelativeIfBelow(string root, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (p.Equals(r, comparison))
        {
            return "";
        }
        // A drive root (C:\ or /) keeps its separator after trimming; do not add a second one.
        var prefix = r.EndsWith(Path.DirectorySeparatorChar) ? r : r + Path.DirectorySeparatorChar;
        return p.StartsWith(prefix, comparison) ? p[prefix.Length..] : null;
    }
}

/// <summary>The package would write outside its allowed places or was changed after the export.</summary>
public sealed class UnsafePackageException(string message) : Exception(message);
