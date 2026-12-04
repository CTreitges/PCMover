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
        if (segments.Any(segment => segment == ".." || segment.Length == 0 || segment.Trim().Length != segment.Length))
        {
            reason = "ungültiger Schlüsselpfad (leerer Teil, Leerzeichen am Rand oder ..)";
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
        reason = "";
        return true;
    }

    /// <summary>
    /// A registry root of one program: HKCU|HKLM\Software\Vendor[\Product] (not Microsoft, Classes, Policies,
    /// WOW6432Node alone), its own uninstall entry, or HKCR\Applications\&lt;exe&gt;. Anything broader would let a
    /// package write keys of other programs or of Windows.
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
        var index = 2;
        if (parts.Length > index && parts[index].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase))
        {
            index++;
        }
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
