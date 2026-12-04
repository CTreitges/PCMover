using System.Globalization;
using Microsoft.Win32;
using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Windows;

/// <summary>Reads registry keys into <see cref="RegistryDump"/> and writes them back value by value.</summary>
public static class RegistryIo
{
    private const int MaxKeysPerProgram = 5000;

    public static RegistryKey? OpenHive(string shortHive, bool forWriting, bool isAdmin) => shortHive.ToUpperInvariant() switch
    {
        "HKCU" => Registry.CurrentUser,
        "HKLM" => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64),
        // HKCR is a merged view; writes go to the machine part as admin, otherwise to the user part.
        "HKCR" when forWriting => isAdmin
            ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"Software\Classes", true)
            : Registry.CurrentUser.CreateSubKey(@"Software\Classes"),
        "HKCR" => Registry.ClassesRoot,
        _ => null,
    };

    /// <summary>Adds the key and all its subkeys to the dump.</summary>
    public static void ExportTree(string keyPath, RegistryDump dump)
    {
        var normalized = RegistryGuard.Normalize(keyPath);
        var hive = normalized.Split('\\')[0];
        var sub = normalized.Length > hive.Length ? normalized[(hive.Length + 1)..] : "";
        using var root = OpenHive(hive, forWriting: false, isAdmin: false);
        using var key = root?.OpenSubKey(sub);
        if (key is not null)
        {
            Walk(key, normalized, dump);
        }
    }

    private static void Walk(RegistryKey key, string path, RegistryDump dump)
    {
        if (dump.Keys.Count >= MaxKeysPerProgram)
        {
            return;
        }
        var entry = new RegistryKeyDump { Path = path };
        foreach (var name in key.GetValueNames())
        {
            try
            {
                entry.Values.Add(ToDump(name, key.GetValueKind(name), key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Unreadable value: skip it, keep the rest.
            }
        }
        dump.Keys.Add(entry);
        foreach (var childName in key.GetSubKeyNames())
        {
            try
            {
                using var child = key.OpenSubKey(childName);
                if (child is not null)
                {
                    Walk(child, $@"{path}\{childName}", dump);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Protected subkey.
            }
        }
    }

    private static RegistryValueDump ToDump(string name, RegistryValueKind kind, object? value) => kind switch
    {
        RegistryValueKind.DWord => new() { Name = name, Kind = "DWord", Data = Convert.ToUInt32(unchecked((uint)(int)value!)).ToString(CultureInfo.InvariantCulture) },
        RegistryValueKind.QWord => new() { Name = name, Kind = "QWord", Data = unchecked((ulong)(long)value!).ToString(CultureInfo.InvariantCulture) },
        RegistryValueKind.MultiString => new() { Name = name, Kind = "MultiString", Data = string.Join('\n', (string[])value!) },
        RegistryValueKind.ExpandString => new() { Name = name, Kind = "ExpandString", Data = (string)value! },
        RegistryValueKind.String => new() { Name = name, Kind = "String", Data = (string)value! },
        _ => new() { Name = name, Kind = "Binary", Data = Convert.ToBase64String(value as byte[] ?? []) },
    };

    /// <summary>
    /// Writes allowed keys. Only values named in the dump are set; other values of the target key stay (data kept).
    /// The previous values go to <paramref name="backup"/>. Returns written and blocked key counts.
    /// </summary>
    public static (int Written, List<string> Blocked) Import(RegistryDump dump, IReadOnlyList<string> programRoots, Func<string, bool> include, bool isAdmin, RegistryDump backup)
    {
        var written = 0;
        var blocked = new List<string>();
        foreach (var keyDump in dump.Keys)
        {
            var path = RegistryGuard.Normalize(keyDump.Path);
            if (!RegistryGuard.IsAllowed(path, programRoots, out _))
            {
                blocked.Add(path);
                continue;
            }
            if (!include(path))
            {
                continue;
            }
            var hive = path.Split('\\')[0];
            var sub = path[(hive.Length + 1)..];
            using var root = OpenHive(hive, forWriting: true, isAdmin);
            if (root is null)
            {
                blocked.Add(path);
                continue;
            }
            using var key = root.CreateSubKey(sub, writable: true);
            var previous = new RegistryKeyDump { Path = path };
            foreach (var value in keyDump.Values)
            {
                if (key.GetValueNames().Contains(value.Name, StringComparer.OrdinalIgnoreCase))
                {
                    previous.Values.Add(ToDump(value.Name, key.GetValueKind(value.Name), key.GetValue(value.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)));
                }
                var (data, kind) = FromDump(value);
                key.SetValue(value.Name, data, kind);
            }
            if (previous.Values.Count > 0)
            {
                backup.Keys.Add(previous);
            }
            written++;
        }
        return (written, blocked);
    }

    private static (object Data, RegistryValueKind Kind) FromDump(RegistryValueDump value) => value.Kind switch
    {
        "DWord" => (unchecked((int)uint.Parse(value.Data, CultureInfo.InvariantCulture)), RegistryValueKind.DWord),
        "QWord" => (unchecked((long)ulong.Parse(value.Data, CultureInfo.InvariantCulture)), RegistryValueKind.QWord),
        "MultiString" => (value.Data.Length == 0 ? Array.Empty<string>() : value.Data.Split('\n'), RegistryValueKind.MultiString),
        "ExpandString" => (value.Data, RegistryValueKind.ExpandString),
        "Binary" => (Convert.FromBase64String(value.Data), RegistryValueKind.Binary),
        _ => (value.Data, RegistryValueKind.String),
    };
}
