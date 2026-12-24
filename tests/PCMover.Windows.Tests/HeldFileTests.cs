using System.Text;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>The task XML lies in a temp file while schtasks reads it: nobody may change it in between (audit P-6).</summary>
public sealed class HeldFileTests : IDisposable
{
    private const string Text = "<Task>Größe</Task>";
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("pcmover-held-");

    public void Dispose() => _work.Delete(recursive: true);

    [Fact]
    public void OthersCanReadTheFileButNotChangeIt()
    {
        using var held = HeldFile.Create(_work.FullName, Text);

        // Read as most programs do, without allowing others to write.
        using (var reader = new StreamReader(new FileStream(held.Path, FileMode.Open, FileAccess.Read, FileShare.Read)))
        {
            Assert.Equal(Text, reader.ReadToEnd());
        }
        Assert.Equal([0xFF, 0xFE], File.ReadAllBytes(held.Path).Take(2));
        Assert.ThrowsAny<IOException>(() => File.WriteAllText(held.Path, "x", Encoding.Unicode));
        Assert.ThrowsAny<IOException>(() => File.Delete(held.Path));
        Assert.ThrowsAny<IOException>(() => File.Move(held.Path, held.Path + ".old"));
        Assert.ThrowsAny<IOException>(() => Directory.Move(_work.FullName, _work.FullName + "-old"));
    }

    [Fact]
    public void NothingIsLeftBehind()
    {
        HeldFile.Create(_work.FullName, Text).Dispose();
        Assert.Empty(_work.EnumerateFileSystemInfos());
    }
}
