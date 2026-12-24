using System.Text;

namespace PCMover.Windows;

internal sealed class HeldFile : IDisposable
{
    private HeldFile(string path) => Path = path;

    public string Path { get; }

    public static HeldFile Create(string directory, string text)
    {
        var path = System.IO.Path.Combine(directory, $"pcmover_{Guid.NewGuid():N}.xml");
        File.WriteAllText(path, text, Encoding.Unicode);
        return new HeldFile(path);
    }

    public void Dispose() => File.Delete(Path);
}
