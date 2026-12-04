namespace PCMover.Core.Model;

/// <summary>
/// Registry keys of one program in a portable JSON form. Replaces the .reg files of v2, so the import can check
/// every key before writing (no blind reg import).
/// </summary>
public sealed class RegistryDump
{
    public List<RegistryKeyDump> Keys { get; set; } = [];
}

public sealed class RegistryKeyDump
{
    /// <summary>Full key path with short hive name, e.g. HKCU\Software\Foo.</summary>
    public string Path { get; set; } = "";
    public List<RegistryValueDump> Values { get; set; } = [];
}

public sealed class RegistryValueDump
{
    /// <summary>Value name; "" is the default value.</summary>
    public string Name { get; set; } = "";

    /// <summary>String, ExpandString, MultiString, DWord, QWord or Binary.</summary>
    public string Kind { get; set; } = "String";

    /// <summary>Text for string kinds, decimal for DWord/QWord, base64 for Binary, lines joined by \n for MultiString.</summary>
    public string Data { get; set; } = "";
}
