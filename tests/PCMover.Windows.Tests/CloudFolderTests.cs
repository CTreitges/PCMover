using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Windows.Tests;

/// <summary>
/// OneDrive marks its folders as reparse points, and it often holds the user's Documents and Desktop. Such a folder is no
/// link: it leads nowhere else, so the import writes into it. The test marks a folder with a tag of its own.
/// </summary>
public sealed class CloudFolderTests : IDisposable
{
    private readonly DirectoryInfo _documents = Directory.CreateTempSubdirectory("pcmover-cloud-");

    public void Dispose() => _documents.Delete(recursive: true);

    [Fact]
    public void AMarkedFolderThatIsNoLinkStaysOpen()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_documents.FullName, "TestApp")).FullName;
        MarkAsReparsePoint(folder);
        Assert.True(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint));

        Assert.Null(PathGuard.FindFolderLink(_documents.FullName, "TestApp"));
        Assert.Null(PackageRules.BlockedPlace(new PackageManifest { ProgramName = "Test App" },
            new PackageFile { Root = KnownRoot.Documents, TargetPath = @"TestApp\notes.txt", Kind = FileKind.Document }, _ => _documents.FullName));
    }

    [Fact]
    public void AJunctionNobodyMayReadIsStillALink()
    {
        // Where it leads cannot be read then, so it must not pass for a plain folder.
        var link = Path.Combine(_documents.FullName, "TestApp");
        Run("cmd.exe", $"/d /c mklink /J \"{link}\" \"{Directory.CreateDirectory(Path.Combine(_documents.FullName, "elsewhere")).FullName}\"");
        Run("icacls.exe", $"\"{link}\" /L /deny *S-1-1-0:(S)");
        try
        {
            string? Blocked(KnownRoot root, FileKind kind) => PackageRules.BlockedPlace(new PackageManifest { ProgramName = "Test App" },
                new PackageFile { Root = root, TargetPath = @"TestApp\a.dat", Kind = kind }, _ => _documents.FullName);

            Assert.Equal(link, PathGuard.FindFolderLink(_documents.FullName, "TestApp"));
            Assert.Contains("Ordner-Verknüpfung", Blocked(KnownRoot.Documents, FileKind.Document), StringComparison.Ordinal);
            Assert.Contains("Ordner-Verknüpfung", Blocked(KnownRoot.LocalAppData, FileKind.Settings), StringComparison.Ordinal);
            Assert.Equal("Unknown", ProgramPlaces.Of(Path.Combine(link, "svc.exe"), [], [_documents.FullName]).ToString());
        }
        finally
        {
            Run("icacls.exe", $"\"{link}\" /L /remove:d *S-1-1-0");
            Directory.Delete(link);
        }
    }

    private static void Run(string tool, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(tool, arguments) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    // REPARSE_GUID_DATA_BUFFER without data: tag, length, reserved, GUID. The tag is none of Microsoft's (bit 31 clear)
    // and carries the directory bit (28), which lets a marked folder keep its contents.
    private static void MarkAsReparsePoint(string folder)
    {
        const uint genericWrite = 0x40000000, openExisting = 3, backupSemanticsAndOpenReparsePoint = 0x02200000, setReparsePoint = 0x000900A4;
        byte[] buffer = [.. BitConverter.GetBytes(0x10000042u), 0, 0, 0, 0, .. Guid.NewGuid().ToByteArray()];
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
