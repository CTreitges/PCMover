using System.Text;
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

    private HeldFile(FileStream hold) => _hold = hold;

    public string Path => _hold.Name;

    /// <summary>Writes the text as UTF-16 with byte order mark, as schtasks expects it.</summary>
    public static HeldFile Create(string directory, string text)
    {
        var path = System.IO.Path.Combine(directory, $"pcmover_{Guid.NewGuid():N}.xml");
        byte[] content = [.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(text)];
        using (var writer = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            writer.Write(content);
        }
        // Opened again only for reading: a reader that allows no writers beside it could not open the file otherwise.
        // The comparison covers the moment between the two.
        var held = new HeldFile(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
        var written = new byte[content.Length];
        if (held._hold.Length != content.Length || held._hold.ReadAtLeast(written, written.Length, throwOnEndOfStream: false) != written.Length || !written.AsSpan().SequenceEqual(content))
        {
            held.Dispose();
            throw new UnsafePackageException("Die Aufgaben-Datei wurde vor dem Anlegen verändert");
        }
        return held;
    }

    public void Dispose()
    {
        _hold.Dispose();
        File.Delete(Path);
    }
}
