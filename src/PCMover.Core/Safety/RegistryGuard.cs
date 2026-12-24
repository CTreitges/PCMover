namespace PCMover.Core.Safety;

/// <summary>
/// Decides which registry keys an import may write (threat T3). Only program keys below Software and file
/// associations below HKCR are allowed; autostart, logon, debugger and policy keys are always blocked.
/// </summary>
public static class RegistryGuard
{
    private static readonly string[] AllowedPrefixes =
    [
        @"HKCU\Software\",
        @"HKLM\Software\",
        @"HKCR\",
    ];

    private static readonly string[] BlockedPrefixes =
    [
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\Software\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Policies",
        @"HKLM\Software\Microsoft\Windows\CurrentVersion\Policies",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Folders",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
        @"HKLM\Software\Microsoft\Windows\CurrentVersion\Explorer\ShellExecuteHooks",
        @"HKLM\Software\Microsoft\Windows NT\CurrentVersion\Winlogon",
        @"HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon",
        @"HKLM\Software\Microsoft\Windows NT\CurrentVersion\Image File Execution Options",
        @"HKLM\Software\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Image File Execution Options",
        @"HKLM\Software\Microsoft\Windows NT\CurrentVersion\Windows",
        @"HKLM\Software\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Windows",
        @"HKLM\Software\Microsoft\Windows NT\CurrentVersion\SilentProcessExit",
        @"HKLM\Software\Policies",
        @"HKCU\Software\Policies",
        @"HKLM\Software\Classes\CLSID",
        @"HKCU\Software\Classes\CLSID",
        @"HKLM\Software\WOW6432Node\Classes\CLSID",
        @"HKLM\Software\Classes\exefile",
        @"HKLM\Software\Classes\*",
        @"HKCU\Software\Classes\exefile",
        @"HKCU\Software\Classes\*",
        @"HKLM\Software\Microsoft\Cryptography",
        @"HKLM\Software\Microsoft\SystemCertificates",
        @"HKCU\Software\Microsoft\SystemCertificates",
        @"HKLM\Software\Microsoft\Windows Defender",
        @"HKCR\exefile",
        @"HKCR\batfile",
        @"HKCR\cmdfile",
        @"HKCR\comfile",
        @"HKCR\scrfile",
        @"HKCR\lnkfile",
        @"HKCR\*",
        @"HKCR\Directory",
        @"HKCR\Folder",
        @"HKCR\Drive",
        @"HKCR\CLSID",
        @"HKCR\.exe",
        @"HKCR\.bat",
        @"HKCR\.cmd",
        @"HKCR\.com",
        @"HKCR\.lnk",
        @"HKCR\.ps1",
        @"HKCR\.scr",
    ];

    /// <summary>
    /// Keys below Software that belong to no program: every program that uses the interface loads the files named there
    /// (Vulkan and OpenXR layers, OpenCL, ODBC, video and audio drivers, the Java and .NET runtimes, plugins). A package
    /// only has to call itself "Vulkan" to claim one of them, so they are blocked whatever the program is called (review
    /// round 3, N1).
    /// </summary>
    private static readonly HashSet<string> SharedLoadKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Khronos", "ODBC", "JavaSoft", "dotnet", @"Intel\MediaSDK", "ASIO", "VST", "MozillaPlugins",
    };

    /// <summary>Browsers start the programs and load the modules named below these keys for their extensions.</summary>
    private static readonly HashSet<string> BrowserHostKeys = new(StringComparer.OrdinalIgnoreCase) { "NativeMessagingHosts", "PKCS11Modules" };

    /// <summary>Browsers install the extensions named in a key "Extensions" below their vendor key.</summary>
    private static readonly HashSet<string> BrowserVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        "Google", "Chromium", "BraveSoftware", "Vivaldi", "Opera Software", "Yandex", "Mozilla",
    };

    private const string UninstallKey = @"\Microsoft\Windows\CurrentVersion\Uninstall\";

    /// <summary>Normalizes long hive names (HKEY_CURRENT_USER) to short ones and trims separators.</summary>
    public static string Normalize(string keyPath)
    {
        // "/" is a normal character in registry key names (e.g. MIME types), not a separator.
        var path = keyPath.Trim().TrimEnd('\\');
        (string Long, string Short)[] hives =
        [
            ("HKEY_CURRENT_USER", "HKCU"),
            ("HKEY_LOCAL_MACHINE", "HKLM"),
            ("HKEY_CLASSES_ROOT", "HKCR"),
            ("HKEY_USERS", "HKU"),
            ("HKEY_CURRENT_CONFIG", "HKCC"),
        ];
        foreach (var (longName, shortName) in hives)
        {
            if (path.StartsWith(longName, StringComparison.OrdinalIgnoreCase))
            {
                path = shortName + path[longName.Length..];
                break;
            }
        }
        return path;
    }

    public static bool IsAllowed(string keyPath, out string reason)
    {
        var path = Normalize(keyPath);
        var segments = path.Split('\\');
        // .NET CreateSubKey drops empty parts ("Software\\Microsoft" becomes Software\Microsoft): check what is written.
        // Windows reads a name only up to a NUL character: "Run\0x" would be the key Run.
        if (segments.Any(segment => segment == ".." || segment.Length == 0 || segment.Trim().Length != segment.Length || segment.Any(char.IsControl)))
        {
            reason = "ungültiger Schlüsselpfad (leerer Teil, Leerzeichen am Rand, Steuerzeichen oder ..)";
            return false;
        }
        var isClasses = segments[0].Equals("HKCR", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\Software\Classes\", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\Software\WOW6432Node\Classes\", StringComparison.OrdinalIgnoreCase);
        string[] handlerParts = ["shell", "shellex", "DropTarget", "DefaultIcon"];
        if (isClasses && segments.Any(s => handlerParts.Contains(s, StringComparer.OrdinalIgnoreCase)))
        {
            reason = "Shell-Handler unter den Dateitypen (Öffnen-mit, Kontextmenü) werden nicht übernommen";
            return false;
        }
        var withSeparator = path + @"\";
        if (!AllowedPrefixes.Any(p => withSeparator.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            reason = "außerhalb von HKCU\\Software, HKLM\\Software und HKCR";
            return false;
        }
        foreach (var blocked in BlockedPrefixes)
        {
            if (path.Equals(blocked, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(blocked + @"\", StringComparison.OrdinalIgnoreCase)
                || (blocked.EndsWith("Run", StringComparison.Ordinal) && IsRunVariant(path, blocked)))
            {
                reason = $"gesperrter Systemschlüssel ({blocked})";
                return false;
            }
        }
        if (LoadPoint(segments) is { } loadPoint)
        {
            reason = $"gesperrt: über {loadPoint} laden andere Programme Dateien";
            return false;
        }
        reason = "";
        return true;
    }

    /// <summary>The part of a key below Software through which other programs load code; null if there is none.</summary>
    private static string? LoadPoint(string[] segments)
    {
        var vendor = VendorIndex(segments);
        if (segments.Length <= vendor || !segments[1].Equals("Software", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var product = string.Join('\\', segments.Skip(vendor).Take(2));
        if (SharedLoadKeys.Contains(segments[vendor]) || SharedLoadKeys.Contains(product))
        {
            return product;
        }
        if (segments.Skip(vendor).FirstOrDefault(BrowserHostKeys.Contains) is { } hosts)
        {
            return hosts;
        }
        return BrowserVendors.Contains(segments[vendor]) && segments.Skip(vendor + 1).Contains("Extensions", StringComparer.OrdinalIgnoreCase)
            ? $"{segments[vendor]}\\…\\Extensions"
            : null;
    }

    /// <summary>Position of the vendor in hive\Software\[WOW6432Node\]vendor.</summary>
    private static int VendorIndex(string[] segments) =>
        segments.Length > 2 && segments[2].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase) ? 3 : 2;

    /// <summary>A value name without control characters; Windows reads "UninstallString\0x" as UninstallString.</summary>
    public static bool IsValidValueName(string? name) => name?.Any(char.IsControl) != true;

    /// <summary>The uninstall entry a key is or lies in (…\CurrentVersion\Uninstall\&lt;id&gt;); null for every other key.</summary>
    public static string? UninstallEntryOf(string keyPath)
    {
        var path = Normalize(keyPath);
        var start = path.IndexOf(UninstallKey, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return null;
        }
        var idStart = start + UninstallKey.Length;
        var idEnd = path.IndexOf('\\', idStart);
        return idEnd < 0 ? path : path[..idEnd];
    }

    /// <summary>
    /// A registry root of one program: HKCU|HKLM\Software\Vendor[\Product] (not Microsoft, Classes, Policies,
    /// WOW6432Node alone), its own uninstall entry, or HKCR\Applications\&lt;exe&gt;. Anything broader would let a
    /// package write keys of other programs or of Windows; anything deeper is a part of another program, and the
    /// export never takes it (WindowsExporter.FindRegistryKeys).
    /// </summary>
    public static bool IsAllowedRoot(string root, out string reason)
    {
        var path = Normalize(root);
        if (!IsAllowed(path, out reason))
        {
            return false;
        }
        var parts = path.Split('\\');
        if (parts[0].Equals("HKCR", StringComparison.OrdinalIgnoreCase))
        {
            var ok = parts.Length == 3 && parts[1].Equals("Applications", StringComparison.OrdinalIgnoreCase)
                && parts[2].EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            reason = ok ? "" : "unter HKCR nur Applications\\<programm>.exe erlaubt";
            return ok;
        }
        // parts: hive, Software, [WOW6432Node], vendor...
        var index = VendorIndex(parts);
        if (parts.Length <= index)
        {
            reason = "zu breiter Registry-Bereich";
            return false;
        }
        var vendor = parts[index];
        if (vendor.Equals("Microsoft", StringComparison.OrdinalIgnoreCase))
        {
            var uninstall = string.Join('\\', parts.Skip(index).Take(4));
            var ok = parts.Length == index + 5 && uninstall.Equals(@"Microsoft\Windows\CurrentVersion\Uninstall", StringComparison.OrdinalIgnoreCase);
            reason = ok ? "" : "unter Software\\Microsoft nur der eigene Uninstall-Eintrag erlaubt";
            return ok;
        }
        string[] notVendors = ["Classes", "Policies", "Clients", "RegisteredApplications", "Wow6432Node"];
        if (notVendors.Contains(vendor, StringComparer.OrdinalIgnoreCase))
        {
            reason = $"Software\\{vendor} gehört keinem einzelnen Programm";
            return false;
        }
        if (parts.Length > index + 2)
        {
            reason = "tiefer als Hersteller\\Programm: gehört zu einem anderen Programm";
            return false;
        }
        reason = "";
        return true;
    }

    /// <summary>Allowed key that lies at or below one of the program's registry roots.</summary>
    public static bool IsAllowed(string keyPath, IReadOnlyList<string> programRoots, out string reason)
    {
        var path = Normalize(keyPath);
        if (!IsAllowed(path, out reason))
        {
            return false;
        }
        foreach (var root in programRoots)
        {
            var r = Normalize(root);
            if ((path.Equals(r, StringComparison.OrdinalIgnoreCase) || path.StartsWith(r + @"\", StringComparison.OrdinalIgnoreCase))
                && IsAllowedRoot(r, out _))
            {
                return true;
            }
        }
        reason = "gehört zu keinem Registry-Bereich des Programms";
        return false;
    }

    // Run, RunOnce, RunOnceEx, RunServices, RunServicesOnce are all autostart keys.
    private static bool IsRunVariant(string path, string runPrefix)
    {
        if (!path.StartsWith(runPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var rest = path[runPrefix.Length..];
        var firstSegment = rest.Split('\\')[0];
        string[] variants = ["", "Once", "OnceEx", "Services", "ServicesOnce"];
        return variants.Any(v => firstSegment.Equals(v, StringComparison.OrdinalIgnoreCase));
    }
}
