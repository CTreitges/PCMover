using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Core.Packaging;

/// <summary>Reads and writes manifest.json and other package JSON files.</summary>
public static class ManifestStore
{
    public const string ManifestFileName = "manifest.json";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>For reading a manifest: null in a field that is never null is an error here, not a crash later.</summary>
    private static readonly JsonSerializerOptions StrictOptions = new(JsonOptions) { RespectNullableAnnotations = true };

    public static void Write(string packageDirectory, PackageManifest manifest) =>
        WriteJsonAtomic(Path.Combine(packageDirectory, ManifestFileName), manifest);

    public static void WriteJsonAtomic<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }

    public static T ReadJson<T>(string path) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions)
        ?? throw new InvalidDataException($"{Path.GetFileName(path)} ist leer");

    /// <summary>
    /// Loads a package manifest. Rejects packages of PCMover v2 (threat T6) and packages whose export did not finish.
    /// A manifest with unusable values is an <see cref="InvalidDataException"/>, so one damaged package never keeps the
    /// others from being checked or listed.
    /// </summary>
    public static PackageManifest Load(string packageDirectory)
    {
        var path = Path.Combine(packageDirectory, ManifestFileName);
        if (!File.Exists(path))
        {
            throw new InvalidDataException($"Kein PCMover-Paket: {ManifestFileName} fehlt in {packageDirectory}");
        }
        try
        {
            return Parse(File.ReadAllText(path));
        }
        // InvalidOperationException: text that is no valid Unicode; ArgumentException: the same field twice.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException($"{ManifestFileName} ist beschädigt: {ReportText.OneLine(ex.Message)}");
        }
    }

    private static PackageManifest Parse(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject obj)
        {
            throw new InvalidDataException($"{ManifestFileName} ist beschädigt");
        }
        var version = FindProperty(obj, "formatVersion");
        if (version is null)
        {
            if (FindProperty(obj, "ProgramName") is not null || FindProperty(obj, "Components") is not null)
            {
                throw new LegacyPackageException();
            }
            throw new InvalidDataException($"{ManifestFileName} hat keine formatVersion");
        }
        if (version is not JsonValue number || !number.TryGetValue<int>(out var format) || format != PackageManifest.CurrentFormatVersion)
        {
            throw new InvalidDataException(
                $"Paketformat {version} wird nicht unterstützt (erwartet {PackageManifest.CurrentFormatVersion})");
        }
        var manifest = obj.Deserialize<PackageManifest>(StrictOptions)
            ?? throw new InvalidDataException($"{ManifestFileName} ist leer");
        // The export leaves such characters out (ProgramScanner). The name starts lines of the report and the log.
        if (ReportText.HasHidden(manifest.ProgramName))
        {
            throw new InvalidDataException($"{ManifestFileName} ist beschädigt: unsichtbare Zeichen im Programmnamen");
        }
        if (!manifest.Complete)
        {
            throw new IncompletePackageException(manifest.ProgramName);
        }
        // The options above do not look at the entries of a list.
        IEnumerable<object?>[] lists =
        [
            manifest.Files, manifest.RegistryFiles, manifest.RegistryRoots, manifest.MetaFileHashes.Values,
            manifest.PathEntries, manifest.Services, manifest.ScheduledTasks, manifest.RatingReasons,
        ];
        if (lists.Any(list => list.Contains(null)))
        {
            throw new InvalidDataException($"{ManifestFileName} ist beschädigt: leerer Eintrag");
        }
        if (manifest.Files.Any(f => f.TargetPath.Length == 0))
        {
            throw new InvalidDataException($"{ManifestFileName} ist beschädigt: Datei ohne Ziel");
        }
        return manifest;
    }

    private static JsonNode? FindProperty(JsonObject obj, string name) =>
        obj.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
}

public sealed class LegacyPackageException()
    : Exception("Dieses Paket wurde mit PCMover v2 erstellt und kann nicht importiert werden. Bitte mit PCMover v3 neu exportieren.");

public sealed class IncompletePackageException(string program)
    : Exception($"Der Export von „{program}“ wurde nicht abgeschlossen (abgebrochen oder fehlgeschlagen). Bitte neu exportieren.");
