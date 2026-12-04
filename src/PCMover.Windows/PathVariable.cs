using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PCMover.Windows;

/// <summary>
/// The PATH of the user or the machine as the registry stores it: raw text with %VAR% unexpanded and its value kind.
/// Environment.Get/SetEnvironmentVariable would expand on read and write REG_SZ.
/// </summary>
internal static class PathVariable
{
    private const string UserKey = "Environment";
    private const string MachineKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    public static (string Raw, RegistryValueKind Kind) Read(EnvironmentVariableTarget target)
    {
        using var key = Open(target, writable: false);
        if (key?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw)
        {
            return ("", RegistryValueKind.ExpandString);
        }
        var kind = key.GetValueKind("Path");
        return (raw, kind is RegistryValueKind.String or RegistryValueKind.ExpandString ? kind : RegistryValueKind.ExpandString);
    }

    public static void Write(EnvironmentVariableTarget target, string raw, RegistryValueKind kind)
    {
        using (var key = Open(target, writable: true) ?? throw new InvalidOperationException($"Umgebungsschlüssel für {target} fehlt"))
        {
            key.SetValue("Path", raw, kind);
        }
        // Like Environment.SetEnvironmentVariable: tell Explorer and other programs that the environment changed.
        // Context7: /websites/learn_microsoft_en-us_windows_win32 - SendMessageTimeoutW, HWND_BROADCAST, SMTO_ABORTIFHUNG.
        SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, "Environment", 0x0002, 1000, out _);
    }

    private static RegistryKey? Open(EnvironmentVariableTarget target, bool writable) => target == EnvironmentVariableTarget.Machine
        ? Registry.LocalMachine.OpenSubKey(MachineKey, writable)
        : Registry.CurrentUser.OpenSubKey(UserKey, writable);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}
