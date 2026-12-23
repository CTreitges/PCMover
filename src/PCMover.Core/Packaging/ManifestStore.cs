using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PCMover.Core.Model;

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
    /// </summary>
    public static PackageManifest Load(string packageDirectory)
    {
        var path = Path.Combine(packageDirectory, ManifestFileName);
        if (!File.Exists(path))
        {
            throw new InvalidDataException($"Kein PCMover-Paket: {ManifestFileName} fehlt in {packageDirectory}");
        }
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{ManifestFileName} ist beschädigt: {ex.Message}");
        }
        if (node is not JsonObject obj)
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
        if (version.GetValueKind() != JsonValueKind.Number || version.GetValue<int>() != PackageManifest.CurrentFormatVersion)
        {
            throw new InvalidDataException(
                $"Paketformat {version} wird nicht unterstützt (erwartet {PackageManifest.CurrentFormatVersion})");
        }
        var manifest = obj.Deserialize<PackageManifest>(JsonOptions)
            ?? throw new InvalidDataException($"{ManifestFileName} ist leer");
        if (!manifest.Complete)
        {
            throw new IncompletePackageException(manifest.ProgramName);
        }
        if (manifest.Files.Any(f => string.IsNullOrEmpty(f.TargetPath)))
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
