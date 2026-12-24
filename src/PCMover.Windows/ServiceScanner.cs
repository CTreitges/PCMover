using Microsoft.Win32;
using PCMover.Core.Safety;

namespace PCMover.Windows;

public sealed record ServiceInfo(string Name, string? DisplayName, string Executable, string? Arguments, int Type, int Start, string Account);

/// <summary>Reads Windows services from HKLM\SYSTEM\CurrentControlSet\Services (no WMI needed).</summary>
public static class ServiceScanner
{
    public static List<ServiceInfo> ReadAll()
    {
        var list = new List<ServiceInfo>();
        using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (services is null)
        {
            return list;
        }
        foreach (var name in services.GetSubKeyNames())
        {
            try
            {
                using var key = services.OpenSubKey(name);
                if (key?.GetValue("ImagePath") is not string imagePath)
                {
                    continue;
                }
                var type = key.GetValue("Type") is int t ? t : 0;
                var start = key.GetValue("Start") is int s ? s : 3;
                var (exe, args) = ParseImagePath(imagePath, type);
                list.Add(new ServiceInfo(name, key.GetValue("DisplayName") as string, exe, args, type, start,
                    // Windows runs a service without this value as LocalSystem, a user service as the signed-in user.
                    key.GetValue("ObjectName") as string ?? ServiceAccounts.LocalSystem));
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // Protected service key: not ours to move.
            }
        }
        return list;
    }

    public static bool IsDriver(int type) => (type & 0x3) != 0;

    /// <summary>Per-user service (SERVICE_USER_SERVICE): Windows starts it as the signed-in user, whatever its account says.</summary>
    public static bool IsUserService(int type) => (type & 0x40) != 0;

    public static string StartModeName(int start) => start switch
    {
        2 => "auto",
        4 => "disabled",
        _ => "demand",
    };

    /// <summary>Splits "C:\Program Files\X\svc.exe" -arg or C:\X\svc.exe -arg into executable and arguments.</summary>
    public static (string Executable, string? Arguments) SplitCommand(string command)
    {
        var text = command.Trim();
        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            if (end > 0)
            {
                var rest = text[(end + 1)..].Trim();
                return (text[1..end], rest.Length == 0 ? null : rest);
            }
        }
        var exeEnd = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeEnd > 0)
        {
            var cut = exeEnd + 4;
            var rest = text[cut..].Trim();
            return (text[..cut], rest.Length == 0 ? null : rest);
        }
        var space = text.IndexOf(' ');
        return space < 0 ? (text, null) : (text[..space], text[(space + 1)..].Trim());
    }

    /// <summary>
    /// Executable and arguments of a service. Driver paths have no arguments and are often unquoted with spaces
    /// (\??\C:\Program Files\x.sys), so they are never split.
    /// </summary>
    internal static (string Executable, string? Arguments) ParseImagePath(string imagePath, int type)
    {
        var expanded = Environment.ExpandEnvironmentVariables(imagePath);
        if (IsDriver(type))
        {
            return (NormalizeDriverPath(expanded.Trim().Trim('"')), null);
        }
        var (exe, args) = SplitCommand(expanded);
        return (NormalizeDriverPath(exe), args);
    }

    // Driver paths often look like \SystemRoot\System32\drivers\x.sys or System32\drivers\x.sys.
    private static string NormalizeDriverPath(string path)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(windows, path[@"\SystemRoot\".Length..]);
        }
        if (path.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            return path[4..];
        }
        if (path.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(windows, path);
        }
        return path;
    }
}
