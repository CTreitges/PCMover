using System.IO.Enumeration;
using System.Runtime.InteropServices;
using PCMover.Core.Safety;

namespace PCMover.Core.Packaging;

/// <summary>
/// Files and folders of the source PC as the export sees them. Junctions and symbolic links stay out: they can lead in
/// a circle or to another place. A folder or file that OneDrive marks as its own is a reparse point as well, but no
/// link, so it belongs to the export.
/// </summary>
public static class SourceFiles
{
    // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS, FILE_ATTRIBUTE_RECALL_ON_OPEN (only in the entry of the parent folder).
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000, RecallOnOpen = (FileAttributes)0x00040000;

    static SourceFiles()
    {
        // Windows can hide from a program that a file is only in the cloud; reading would then download it unasked.
        // https://learn.microsoft.com/windows-hardware/drivers/ddi/ntifs/nf-ntifs-rtlsetprocessplaceholdercompatibilitymode
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134))
        {
            const byte exposePlaceholders = 2;
            _ = RtlSetProcessPlaceholderCompatibilityMode(exposePlaceholders);
        }
    }

    /// <summary>All files below the folder, and for each whether its content is only in the cloud.</summary>
    public static IEnumerable<(string Path, bool OnlyInCloud)> Below(string folder)
    {
        using var files = new Walk<(string, bool)>(folder, folders: false, (ref FileSystemEntry entry) => (entry.ToFullPath(), IsOnlyInCloud(entry.Attributes)));
        while (files.MoveNext())
        {
            yield return files.Current;
        }
    }

    /// <summary>The folders directly in the folder.</summary>
    public static IEnumerable<string> FoldersIn(string folder)
    {
        using var folders = new Walk<string>(folder, folders: true, (ref FileSystemEntry entry) => entry.ToFullPath());
        while (folders.MoveNext())
        {
            yield return folders.Current;
        }
    }

    /// <param name="folders">The folders directly in the folder; otherwise all files below it.</param>
    private sealed class Walk<T>(string folder, bool folders, FileSystemEnumerable<T>.FindTransform transform)
        : FileSystemEnumerator<T>(folder, new EnumerationOptions { RecurseSubdirectories = !folders, IgnoreInaccessible = true, AttributesToSkip = 0 })
    {
        private const int CannotAccessFile = 1920;

        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry) => entry.IsDirectory == folders && !IsLink(ref entry);

        protected override bool ShouldRecurseIntoEntry(ref FileSystemEntry entry) => !IsLink(ref entry);

        protected override T TransformEntry(ref FileSystemEntry entry) => transform(ref entry);

        /// <summary>
        /// A marked folder whose owner is gone cannot be opened. The search goes through folders of other programs, which
        /// must not stop the export. In the program's own folder any other error does: files would be missing unseen.
        /// </summary>
        protected override bool ContinueOnError(int error) => folders || error == CannotAccessFile;
    }

    /// <summary>Whether reading the file would download it first.</summary>
    public static bool IsOnlyInCloud(string file) => IsOnlyInCloud(File.GetAttributes(file) & ~RecallOnOpen);

    private static bool IsOnlyInCloud(FileAttributes attributes) => (attributes & (RecallOnDataAccess | RecallOnOpen | FileAttributes.Offline)) != 0;

    private static bool IsLink(ref FileSystemEntry entry) =>
        entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && PathGuard.StandsForAnotherPlace(AnyLength(entry.ToFullPath()));

    /// <summary>Without the prefix Windows reads no tag at a path of 260 characters or more, and the entry would pass for a link.</summary>
    private static string AnyLength(string path) =>
        !OperatingSystem.IsWindows() || path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
        : @"\\?\" + path;

    [DllImport("ntdll.dll")]
    private static extern sbyte RtlSetProcessPlaceholderCompatibilityMode(byte mode);
}
