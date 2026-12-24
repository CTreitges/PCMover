using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PCMover.Windows.Tests;

/// <summary>Turns an empty folder into a reparse point that no command of Windows creates. Needs no admin rights.</summary>
internal static class ReparsePoints
{
    /// <summary>A tag that is none of Microsoft's (bit 31 clear); the directory bit (28) lets the folder keep its contents.</summary>
    public const uint OwnTag = 0x10000042;

    /// <summary>The same, but it stands for another place (name surrogate, bit 29; not together with bit 28), in a way .NET cannot read.</summary>
    public const uint OwnLinkTag = 0x20000042;

    public static void Mark(string folder, uint tag) =>
        // REPARSE_GUID_DATA_BUFFER without data: tag, length, reserved, GUID.
        Set(folder, [.. BitConverter.GetBytes(tag), 0, 0, 0, 0, .. Guid.NewGuid().ToByteArray()]);

    /// <param name="target">As Windows stores it, e.g. \??\C:\Foo; mklink takes only some of the spellings.</param>
    public static void MakeJunction(string folder, string target)
    {
        var name = Encoding.Unicode.GetBytes(target);
        // REPARSE_DATA_BUFFER of a mount point: offset and length of the name, then of a name to show, which stays empty.
        byte[] data = [.. Short(0), .. Short(name.Length), .. Short(name.Length + 2), .. Short(0), .. name, 0, 0, 0, 0];
        Set(folder, [.. BitConverter.GetBytes(0xA0000003u), .. Short(data.Length), 0, 0, .. data]);
    }

    private static byte[] Short(int value) => BitConverter.GetBytes((ushort)value);

    private static void Set(string folder, byte[] buffer)
    {
        const uint genericWrite = 0x40000000, openExisting = 3, backupSemanticsAndOpenReparsePoint = 0x02200000, setReparsePoint = 0x000900A4;
        Directory.CreateDirectory(folder);
        using var handle = CreateFile(folder, genericWrite, 0, 0, openExisting, backupSemanticsAndOpenReparsePoint, 0);
        if (handle.IsInvalid || !DeviceIoControl(handle, setReparsePoint, buffer, buffer.Length, 0, 0, out _, 0))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, nint output, int outputSize, out int returned, nint overlapped);
}
