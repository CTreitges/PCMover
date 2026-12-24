using Microsoft.Win32;
using PCMover.Core.Model;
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

    // The first dump of the entry must not make it look like an entry of the package for the second one.
    [Fact]
    public void NamingTheEntryTwiceDoesNotOpenIt()
    {
        Existing("Adobe Acrobat Reader");

        var (written, _) = Import("Foo", new RegistryKeyDump { Path = $@"HKCU\{_entry}", Values = [Text("DisplayName", "Foo")] }, Entry("Foo"));

        Assert.Equal(0, written);
        Assert.Equal("original", Value("UninstallString"));
    }

    [Fact]
    public void OwnEntryIsUpdatedButKeepsItsCommands()
    {
        Existing("Foo 1.2");

        var (written, blocked) = Import("Foo 1.3", Entry("Foo 1.3"));

        Assert.Equal(1, written);
        Assert.Empty(blocked);
        Assert.Equal("Foo 1.3", Value("DisplayName"));
        Assert.Equal("Foo GmbH", Value("Publisher"));
        Assert.All(["UninstallString", "QuietUninstallString", "ModifyPath"], name => Assert.Equal("original", Value(name)));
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
        foreach (var name in new[] { "UninstallString", "QuietUninstallString", "ModifyPath" })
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
        ],
    };

    private static RegistryValueDump Text(string name, string data) => new() { Name = name, Kind = "String", Data = data };

    private (int Written, List<string> Blocked) Import(string programName, params RegistryKeyDump[] keys) =>
        RegistryIo.Import(new RegistryDump { Keys = [.. keys] }, programName, [$@"HKCU\{_entry}"], _ => true, isAdmin: false, new RegistryDump());

    private object? Value(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(_entry);
        return key?.GetValue(name);
    }
}
