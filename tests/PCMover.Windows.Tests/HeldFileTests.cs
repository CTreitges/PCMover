using System.Diagnostics;
using System.Text;
using PCMover.Core.Safety;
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

        Assert.Equal(Text, Read(held.Path));
        Assert.Equal([0xFF, 0xFE], File.ReadAllBytes(held.Path).Take(2));
        Assert.ThrowsAny<IOException>(() => File.WriteAllText(held.Path, "x", Encoding.Unicode));
        Assert.ThrowsAny<IOException>(() => File.Delete(held.Path));
        Assert.ThrowsAny<IOException>(() => File.Move(held.Path, held.Path + ".old"));
        Assert.ThrowsAny<IOException>(() => Directory.Move(_work.FullName, _work.FullName + "-old"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Temp")]
    public void JunctionOnTheWayCannotSwapTheFile(string below)
    {
        // The temp folder, or a folder above it, is a junction that is pointed at another folder while the file is held.
        var real = Directory.CreateDirectory(Path.Combine(_work.FullName, "real", below)).FullName;
        var other = Directory.CreateDirectory(Path.Combine(_work.FullName, "other", below)).FullName;
        var link = Path.Combine(_work.FullName, "link");
        PointJunctionAt(link, Path.Combine(_work.FullName, "real"));
        try
        {
            using (var held = HeldFile.Create(Path.Combine(link, below), Text))
            {
                PointJunctionAt(link, Path.Combine(_work.FullName, "other"));
                File.WriteAllText(Path.Combine(other, Path.GetFileName(held.Path)), "<Task>other</Task>", Encoding.Unicode);

                Assert.Equal(Text, Read(held.Path));
            }
            Assert.Empty(Directory.EnumerateFiles(real));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void FileChangedBeforeItIsHeldIsRefusedAndRemoved()
    {
        Assert.Throws<UnsafePackageException>(() => HeldFile.Create(_work.FullName, Text, path => File.WriteAllText(path, "<Task>other</Task>", Encoding.Unicode)));
        Assert.Empty(_work.EnumerateFileSystemInfos());
    }

    [Fact]
    public void FileThatCannotBeHeldIsRemoved()
    {
        // Somebody has it open for writing; the open handle allows deleting, so nothing may be left afterwards.
        FileStream? other = null;
        Assert.ThrowsAny<IOException>(() => HeldFile.Create(_work.FullName, Text, path => other = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)));
        other!.Dispose();
        Assert.Empty(_work.EnumerateFileSystemInfos());
    }

    [Fact]
    public void NothingIsLeftBehind()
    {
        HeldFile.Create(_work.FullName, Text).Dispose();
        Assert.Empty(_work.EnumerateFileSystemInfos());
    }

    /// <summary>Reads as most programs do, without allowing others to write.</summary>
    private static string Read(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
        return reader.ReadToEnd();
    }

    private static void PointJunctionAt(string link, string target)
    {
        if (Directory.Exists(link))
        {
            Directory.Delete(link);
        }
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true };
        using var mklink = Process.Start(start)!;
        mklink.StandardOutput.ReadToEnd();
        mklink.WaitForExit();
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint), $"no junction: {link}");
    }
}
