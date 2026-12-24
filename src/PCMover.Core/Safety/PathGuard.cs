using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PCMover.Core.Safety;

/// <summary>
/// Keeps relative paths from a package inside their root folder (threat T2: path escape).
/// Accepts both \ and / as separators, so packages made on Windows are checked the same way in tests on Linux.
/// </summary>
public static partial class PathGuard
{
    /// <summary>Longest file or folder name NTFS can store.</summary>
    private const int MaxNameLength = 255;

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
        // Check the path the way Windows will read it (review round 2: "Windows.\System32" became C:\Windows\System32).
        foreach (var segment in relative.Split('\\', '/'))
        {
            if (segment == "..")
            {
                reason = "Pfad verlässt den Zielordner (..)";
                return false;
            }
            if (segment.Trim().Length == 0 || segment == ".")
            {
                reason = "leerer Pfadteil";
                return false;
            }
            if (segment.EndsWith('.') || segment.EndsWith(' ') || segment.StartsWith(' '))
            {
                reason = "Pfadteil endet mit Punkt oder Leerzeichen (Windows würde ihn umdeuten)";
                return false;
            }
            if (segment.Length > MaxNameLength)
            {
                reason = "Pfadteil länger als 255 Zeichen";
                return false;
            }
            if (IsShortName(segment))
            {
                reason = "Kurzname (8.3) im Pfad";
                return false;
            }
            if (DeviceName().IsMatch(segment))
            {
                reason = "Gerätename im Pfad";
                return false;
            }
        }
        if (relative.IndexOfAny(['<', '>', '"', '|', '?', '*']) >= 0 || relative.Any(c => c < ' '))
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

    /// <summary>
    /// The first folder below <paramref name="root"/> on the way to <paramref name="relativeFolder"/> (included) that is
    /// a junction or another link on this PC, or null. Such a folder is a second name for another place, which rules on
    /// the path text cannot see. The root itself does not count: this PC says where it is, not the package. Neither does
    /// a folder that OneDrive marks as its own: it is a reparse point as well, but leads nowhere else.
    /// </summary>
    public static string? FindFolderLink(string root, string relativeFolder)
    {
        if (!IsSafeRelative(relativeFolder, out _))
        {
            // Refused for its text already, wherever it leads.
            return null;
        }
        var folder = root;
        foreach (var segment in relativeFolder.Split('\\', '/', StringSplitOptions.RemoveEmptyEntries))
        {
            folder = Path.Combine(folder, segment);
            try
            {
                if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint) && StandsForAnotherPlace(folder))
                {
                    return folder;
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Not there yet, so nothing below it is either; the import creates plain folders.
                return null;
            }
        }
        return null;
    }

    /// <summary>
    /// Whether a reparse point is a second name for another place (junction, symbolic link, mounted drive). Windows says so
    /// in its tag, which stands in the entry of the parent folder: it can be read even if the link itself may not. If the
    /// tag is not there either, the folder counts as a link.
    /// </summary>
    internal static bool StandsForAnotherPlace(string reparsePoint)
    {
        if (!OperatingSystem.IsWindows())
        {
            return true;
        }
        // Context7: /websites/learn_microsoft_en-us_windows_win32 - WIN32_FIND_DATAW.dwReserved0, IsReparseTagNameSurrogate.
        var search = FindFirstFile(Path.TrimEndingDirectorySeparator(reparsePoint), out var entry);
        if (search == InvalidHandle)
        {
            return true;
        }
        FindClose(search);
        return (entry.ReparseTag & 0x20000000) != 0;
    }

    private const nint InvalidHandle = -1;

    // Pack: Windows stores the times as two 32-bit halves, so nothing is padded in front of them.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct FindData
    {
        public uint Attributes;
        public long Created;
        public long Accessed;
        public long Written;
        public uint SizeHigh;
        public uint SizeLow;
        public uint ReparseTag;
        public uint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string ShortName;
    }

    [DllImport("kernel32.dll", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint FindFirstFile(string path, out FindData entry);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(nint search);

    /// <summary>More links than on any way that leads somewhere; junctions can also lead in a circle.</summary>
    public const int MaxLinks = 32;

    /// <summary>
    /// The place a junction or another link names, or null if the folder is none. Throws if the link names it in a way only
    /// Windows understands, e.g. a drive without a letter (Volume{…}, GLOBALROOT\Device\…): .NET takes that for a path
    /// below another folder, and there is nothing.
    /// </summary>
    public static string? LinkTarget(string folder)
    {
        if (new DirectoryInfo(folder) is not { Exists: true } info || !info.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || info.ResolveLinkTarget(returnFinalTarget: false) is not { } target)
        {
            return null;
        }
        var name = info.LinkTarget ?? "";
        var isDevice = name.StartsWith(@"\\?\", StringComparison.Ordinal) || name.StartsWith(@"\\.\", StringComparison.Ordinal);
        return isDevice || !Path.IsPathFullyQualified(name) && !target.Exists
            ? throw new IOException($"Das Ziel der Ordner-Verknüpfung {folder} lässt sich nicht feststellen")
            : target.FullName;
    }

    /// <summary>
    /// The path with the first junction or other link on the way replaced by the place it names, or null if there is
    /// none. One link at a time, so that the caller can stop at the first name it accepts.
    /// </summary>
    public static string? FollowFirstLink(string path)
    {
        var full = Path.GetFullPath(path);
        var folder = Path.GetPathRoot(full)!;
        var segments = full[folder.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            folder = Path.Combine(folder, segments[i]);
            if (LinkTarget(folder) is { } target)
            {
                return Path.Combine([target, .. segments[(i + 1)..]]);
            }
        }
        return null;
    }

    /// <summary>The folder with every link on the way to it resolved; parts that do not exist stay as they are.</summary>
    public static string RealFolder(string folder)
    {
        var real = Path.GetFullPath(folder);
        for (var links = 0; links < MaxLinks; links++)
        {
            if (FollowFirstLink(real) is not { } next)
            {
                return real;
            }
            real = next;
        }
        throw new IOException($"Zu viele Ordner-Verknüpfungen auf dem Weg zu {folder}");
    }

    /// <summary>8.3 short names like PROGRA~1 or WINDOW~1 point to other folders than their text says.</summary>
    internal static bool IsShortName(string segment) => ShortName().IsMatch(segment);

    [GeneratedRegex(@"~\d", RegexOptions.CultureInvariant)]
    private static partial Regex ShortName();

    // CON, PRN, AUX, NUL, COM1–9, LPT1–9, also with an extension (nul.txt): Windows opens the device.
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();
}

/// <summary>The package would write outside its allowed places or was changed after the export.</summary>
public sealed class UnsafePackageException(string message) : Exception(message);
