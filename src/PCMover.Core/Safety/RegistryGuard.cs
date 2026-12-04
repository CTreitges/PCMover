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
        var path = keyPath.Trim().TrimEnd('\\').Replace('/', '\\');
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
        if (path.Split('\\').Any(segment => segment == ".."))
        {
            reason = "ungültiger Schlüsselpfad";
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
