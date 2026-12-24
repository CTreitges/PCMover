using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PCMover.Core.Safety;

namespace PCMover.Windows;

/// <summary>
/// A temp file that another program reads (schtasks takes a task only as a file). From the check in
/// <see cref="Create"/> until <see cref="Dispose"/> it stays open, so nobody can change, replace or rename it; reading
/// stays possible. Otherwise a program of the same user could swap the checked task before it is registered.
/// </summary>
internal sealed class HeldFile : IDisposable
{
    private readonly FileStream _hold;

    private HeldFile(FileStream hold, string path)
    {
        _hold = hold;
        Path = path;
    }

    /// <summary>
    /// Where the open file really lies. The path it was created with may lead through a junction, which could be pointed
    /// at another folder while the file is held; the real folders cannot be renamed as long as it is open.
    /// </summary>
    public string Path { get; }

    /// <summary>Writes the text as UTF-16 with byte order mark, as schtasks expects it.</summary>
    /// <param name="written">For tests: called between writing and holding, the one moment somebody could interfere.</param>
    public static HeldFile Create(string directory, string text, Action<string>? written = null)
    {
        var path = System.IO.Path.Combine(directory, $"pcmover_{Guid.NewGuid():N}.xml");
        byte[] content = [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(text)];
        using (var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            writer.Write(content);
        }
        FileStream? hold = null;
        try
        {
            written?.Invoke(path);
            // Opened again only for reading: a reader that allows no writers beside it could not open the file otherwise.
            // The comparison covers the moment between the two.
            hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var found = new byte[content.Length];
            if (hold.Length != content.Length || hold.ReadAtLeast(found, found.Length, throwOnEndOfStream: false) != found.Length || !found.AsSpan().SequenceEqual(content))
            {
                throw new UnsafePackageException("Die Aufgaben-Datei wurde vor dem Anlegen verändert");
            }
            return new HeldFile(hold, RealPath(hold.SafeFileHandle));
        }
        catch
        {
            hold?.Dispose();
            Delete(path);
            throw;
        }
    }

    public void Dispose()
    {
        _hold.Dispose();
        Delete(Path);
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still open elsewhere: a leftover temp file must not hide how the import ended.
        }
    }

    private static string RealPath(SafeFileHandle file)
    {
        var buffer = new char[32768];
        var length = GetFinalPathNameByHandleW(file, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
        {
            throw new Win32Exception();
        }
        // "\\?\C:\..." and "\\?\UNC\server\..." in the form every program understands.
        var path = new string(buffer, 0, (int)length);
        return path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path[8..]
            : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
            : path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
