using System.Text.Json;
using PCMover.Core.Safety;

namespace PCMover.Core.Packaging;

/// <summary>A package folder found below the folder the user picked, with the name to show before it is loaded.</summary>
public sealed record FoundPackage(string Name, string Folder);

/// <summary>Finds package folders (each with a manifest.json) for import and check; shared by CLI and GUI.</summary>
public static class PackageFinder
{
    /// <summary>The folder itself if it is a package, otherwise its direct subfolders that are packages.</summary>
    public static List<FoundPackage> Find(string folder)
    {
        if (File.Exists(Path.Combine(folder, ManifestStore.ManifestFileName)))
        {
            return [new FoundPackage(ReadName(folder), folder)];
        }
        return Directory.Exists(folder)
            ? [.. Directory.EnumerateDirectories(folder)
                .Where(d => File.Exists(Path.Combine(d, ManifestStore.ManifestFileName)))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(d => new FoundPackage(ReadName(d), d))]
            : [];
    }

    /// <summary>Bytes of all files in the package, the weight of its import in the overall progress.</summary>
    public static long Size(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

    /// <summary>Program name from the manifest without validating it (v2 manifests too); folder name if unreadable.</summary>
    private static string ReadName(string folder)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, ManifestStore.ManifestFileName)));
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in doc.RootElement.EnumerateObject())
                {
                    if (property.Name.Equals("programName", StringComparison.OrdinalIgnoreCase)
                        && property.Value.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(property.Value.GetString()))
                    {
                        return ReportText.OneLine(property.Value.GetString()!);
                    }
                }
            }
        }
        // InvalidOperationException: text that is no valid Unicode.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // Broken manifest: the load or the import reports it.
        }
        return Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
    }
}
