using Microsoft.Win32;
using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>
/// N1 (review round 3): the ID of an uninstall entry comes from the package and may be the ID of another program.
/// The tests write only below an own entry with a random ID in HKCU and remove it again.
/// </summary>
public sealed class UninstallEntryTests : IDisposable
{
    private readonly string _entry = $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\PCMoverTests_{Guid.NewGuid():N}";

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_entry, throwOnMissingSubKey: false);

    [Fact]
    public void EntryOfAnotherProgramStaysAsItIs()
    {
        Existing("Adobe Acrobat Reader");

        var (written, blocked) = Import("Foo", Entry("Foo"), new RegistryKeyDump { Path = $@"HKCU\{_entry}\Sub", Values = [Text("X", "evil")] });

        Assert.Equal(0, written);
        Assert.Equal([$@"HKCU\{_entry}", $@"HKCU\{_entry}\Sub"], blocked);
        Assert.Equal("Adobe Acrobat Reader", Value("DisplayName"));
        Assert.Equal("original", Value("UninstallString"));
        Assert.Null(Registry.CurrentUser.OpenSubKey($@"{_entry}\Sub"));
    }

    [Fact]
    public void NamingAForeignEntryTwiceDoesNotOpenIt()
    {
        Existing("Adobe Acrobat Reader");

        var (written, _) = Import("Foo", new RegistryKeyDump { Path = $@"HKCU\{_entry}", Values = [Text("DisplayName", "Foo")] }, Entry("Foo"));

        Assert.Equal(0, written);
        Assert.Equal("original", Value("UninstallString"));
    }

    // What counts is the entry before the import: its own first dump does not turn a new entry into an existing one.
    [Fact]
    public void ANewEntryNamedTwiceIsWrittenWhole()
    {
        var (written, _) = Import("Foo", new RegistryKeyDump { Path = $@"HKCU\{_entry}", Values = [Text("DisplayName", "Foo")] }, Entry("Foo"));

        Assert.Equal(2, written);
        Assert.Equal("from package", Value("UninstallString"));
    }

    // Windows reads a value name only up to a NUL character: "UninstallString\0x" would replace UninstallString.
    [Fact]
    public void AValueNameWithANulCharacterIsNotWritten()
    {
        Existing("Foo 1.2");

        var (_, blocked) = Import("Foo", new RegistryKeyDump { Path = $@"HKCU\{_entry}", Values = [Text("UninstallString\0x", "evil"), Text("Publisher", "Foo GmbH")] });

        Assert.Equal("original", Value("UninstallString"));
        Assert.Equal("Foo GmbH", Value("Publisher"));
        Assert.Contains(blocked, b => b.StartsWith($@"HKCU\{_entry}", StringComparison.Ordinal) && b.Contains("UninstallString"));
        Assert.DoesNotContain(blocked, b => b.Any(char.IsControl));
    }

    // .NET takes the micro sign and the Greek letter for the same letter in two cases, Windows keeps two entries: a new
    // entry with one of them says nothing about the entry with the other.
    [Fact]
    public void AnEntryThatOnlyDotNetTakesForTheSameIsLookedUpOnItsOwn()
    {
        string micro = _entry + "\u00B5", greek = _entry + "\u039C";
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(micro))
            {
                key.SetValue("DisplayName", "Adobe Acrobat Reader");
                key.SetValue("UninstallString", "original");
            }
            var dump = new RegistryDump
            {
                Keys =
                [
                    new RegistryKeyDump { Path = $@"HKCU\{greek}", Values = [Text("DisplayName", "Foo")] },
                    new RegistryKeyDump { Path = $@"HKCU\{micro}", Values = [Text("UninstallString", "evil")] },
                ],
            };

            var (written, blocked) = RegistryIo.Import(dump, "Foo", [$@"HKCU\{greek}", $@"HKCU\{micro}"], _ => true, isAdmin: false, new RegistryDump());

            Assert.Equal(1, written);
            Assert.Equal([$@"HKCU\{micro}"], blocked);
            using var foreign = Registry.CurrentUser.OpenSubKey(micro);
            Assert.Equal("original", foreign!.GetValue("UninstallString"));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(micro, throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree(greek, throwOnMissingSubKey: false);
        }
    }

    // A line break in a key name must not look like a line of its own in the log and the report.
    [Fact]
    public void ABlockedKeyIsNamedOnOneLine()
    {
        var (written, blocked) = Import("Foo", new RegistryKeyDump { Path = $"HKCU\\{_entry}\\a\r\nCOPIED b" });

        Assert.Equal(0, written);
        Assert.Equal([$@"HKCU\{_entry}\a??COPIED b"], blocked);
    }

    // The whole import, so that the name of the package reaches the comparison.
    [Theory]
    [InlineData("Foo 1.2", "Foo GmbH")]
    [InlineData("Adobe Acrobat Reader", null)]
    public async Task ImportComparesTheEntryWithTheNameOfThePackage(string existing, string? publisher)
    {
        Existing(existing);
        var work = Directory.CreateTempSubdirectory("pcmover-uninstall-");
        try
        {
            var package = Path.Combine(work.FullName, "pkg");
            Directory.CreateDirectory(package);
            var plan = new ExportPlan
            {
                Manifest = new PackageManifest { ProgramName = "Foo 1.3", RegistryRoots = [$@"HKCU\{_entry}"] },
                Registry = new RegistryDump { Keys = [Entry("Foo 1.3")] },
            };
            using var log = new OperationLog(null);
            var options = new ImportOptions { BackupRoot = Path.Combine(work.FullName, "backup"), UseWinget = false };
            await new JobQueue<int>(1).RunAsync([new JobItem<int>("Foo", 1, 0)], (_, ctx) => PackageWriter.WriteAsync(plan, package, ctx, log), null, CancellationToken.None);
            var results = await new JobQueue<int>(1).RunAsync([new JobItem<int>("Foo", 1, 0)],
                (_, ctx) => WindowsImporter.ImportAsync(package, options, ctx, log), null, CancellationToken.None);

            Assert.True(results[0].Error is null, results[0].Error);
            Assert.Equal(publisher, Value("Publisher"));
            Assert.Equal("original", Value("UninstallString"));
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    [Fact]
    public void OwnEntryIsUpdatedButKeepsItsCommands()
    {
        Existing("Foo 1.2");

        var backup = new RegistryDump();
        var (written, blocked) = Import("Foo 1.3", backup, Entry("Foo 1.3"));

        Assert.Equal(1, written);
        Assert.Empty(blocked);
        Assert.Equal("Foo 1.3", Value("DisplayName"));
        Assert.Equal("Foo GmbH", Value("Publisher"));
        Assert.All(["UninstallString", "QuietUninstallString", "ModifyPath", "BundleCachePath"], name => Assert.Equal("original", Value(name)));
        // Saved is what was replaced, not what stayed.
        Assert.Equal(["Foo 1.2"], backup.Keys.SelectMany(k => k.Values).Select(v => v.Data));
    }

    [Fact]
    public void NewEntryIsWrittenWhole()
    {
        var (written, blocked) = Import("Foo", Entry("Foo"));

        Assert.Equal(1, written);
        Assert.Empty(blocked);
        Assert.Equal("Foo", Value("DisplayName"));
        Assert.Equal("from package", Value("UninstallString"));
    }

    private void Existing(string displayName)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_entry);
        key.SetValue("DisplayName", displayName);
        foreach (var name in new[] { "UninstallString", "QuietUninstallString", "ModifyPath", "BundleCachePath" })
        {
            key.SetValue(name, "original");
        }
    }

    private RegistryKeyDump Entry(string displayName) => new()
    {
        Path = $@"HKCU\{_entry}",
        Values =
        [
            Text("DisplayName", displayName), Text("Publisher", "Foo GmbH"), Text("UninstallString", "from package"),
            Text("quietuninstallstring", "from package"), Text("ModifyPath", "from package"),
            Text("BundleCachePath", "from package"),
        ],
    };

    private static RegistryValueDump Text(string name, string data) => new() { Name = name, Kind = "String", Data = data };

    private (int Written, List<string> Blocked) Import(string programName, params RegistryKeyDump[] keys) => Import(programName, new RegistryDump(), keys);

    private (int Written, List<string> Blocked) Import(string programName, RegistryDump backup, params RegistryKeyDump[] keys) =>
        RegistryIo.Import(new RegistryDump { Keys = [.. keys] }, programName, [$@"HKCU\{_entry}"], _ => true, isAdmin: false, backup);

    private object? Value(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(_entry);
        return key?.GetValue(name);
    }
}
