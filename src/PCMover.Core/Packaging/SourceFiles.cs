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
    public static IEnumerable<(string Path, bool OnlyInCloud)> Below(string folder) =>
        new FileSystemEnumerable<(string, bool)>(folder, (ref FileSystemEntry entry) => (entry.ToFullPath(), IsOnlyInCloud(entry.Attributes)), Options(recurse: true))
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && !IsLink(ref entry),
            ShouldRecursePredicate = (ref FileSystemEntry entry) => !IsLink(ref entry),
        };

    /// <summary>The folders directly in the folder.</summary>
    public static IEnumerable<string> FoldersIn(string folder) =>
        new FileSystemEnumerable<string>(folder, (ref FileSystemEntry entry) => entry.ToFullPath(), Options(recurse: false))
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => entry.IsDirectory && !IsLink(ref entry),
        };

    /// <summary>Whether reading the file would download it first.</summary>
    public static bool IsOnlyInCloud(string file) => IsOnlyInCloud(File.GetAttributes(file));

    private static bool IsOnlyInCloud(FileAttributes attributes) => (attributes & (RecallOnDataAccess | RecallOnOpen | FileAttributes.Offline)) != 0;

    private static bool IsLink(ref FileSystemEntry entry) =>
        entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && PathGuard.StandsForAnotherPlace(entry.ToFullPath());

    private static EnumerationOptions Options(bool recurse) =>
        new() { RecurseSubdirectories = recurse, IgnoreInaccessible = true, AttributesToSkip = 0 };

    [DllImport("ntdll.dll")]
    private static extern sbyte RtlSetProcessPlaceholderCompatibilityMode(byte mode);
}
