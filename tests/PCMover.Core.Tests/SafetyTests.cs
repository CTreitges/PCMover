using PCMover.Core.Safety;

namespace PCMover.Core.Tests;

public class PathGuardTests
{
    [Theory]
    [InlineData(@"Foo\bar.dll")]
    [InlineData("Foo/bar.dll")]
    [InlineData("")]
    [InlineData(@"a\b\c\d.txt")]
    public void SafeRelativePathsAreAccepted(string path) => Assert.True(PathGuard.IsSafeRelative(path, out _));

    [Theory]
    [InlineData(@"..\Windows\System32\evil.dll")]
    [InlineData(@"Foo\..\..\evil.dll")]
    [InlineData("../evil")]
    [InlineData(@"\Windows\evil.dll")]
    [InlineData("/etc/passwd")]
    [InlineData(@"C:\Windows\evil.dll")]
    [InlineData(@"\\server\share\evil.dll")]
    [InlineData("file.txt:stream")]
    [InlineData(@"Foo\ \bar")]
    [InlineData("a|b")]
    public void EscapingPathsAreRejected(string path)
    {
        Assert.False(PathGuard.IsSafeRelative(path, out var reason));
        Assert.NotEmpty(reason);
    }

    [Fact]
    public void NamesNoWindowsFolderCanHaveAreRejected()
    {
        // Windows answers such a name with an IOException as soon as the check looks for it on this PC.
        Assert.False(PathGuard.IsSafeRelative("Tools\u0001\\Foo", out _));
        Assert.False(PathGuard.IsSafeRelative("Tools\\" + new string('a', 256), out _));
        Assert.True(PathGuard.IsSafeRelative("Tools\\" + new string('a', 255), out _));
    }

    [Fact]
    public void ResolveStaysBelowRoot()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        var full = PathGuard.Resolve(root, @"sub\file.txt");
        Assert.StartsWith(root, full);
        Assert.EndsWith(Path.Combine("sub", "file.txt"), full);
        Assert.Throws<UnsafePackageException>(() => PathGuard.Resolve(root, @"..\outside.txt"));
    }

    [Fact]
    public void RelativeIfBelowFindsChildrenOnly()
    {
        var root = Path.Combine(Path.GetTempPath(), "pcm-root");
        Assert.Equal("", PathGuard.RelativeIfBelow(root, root));
        Assert.Equal(Path.Combine("a", "b"), PathGuard.RelativeIfBelow(root, Path.Combine(root, "a", "b")));
        Assert.Null(PathGuard.RelativeIfBelow(root, root + "-other"));
    }

    [Fact]
    public void RelativeIfBelowWorksForDriveRoots()
    {
        // Regression: C:\ (or /) already ends with a separator; C:\Miniconda was "not below C:\".
        var driveRoot = Path.GetPathRoot(Path.GetTempPath())!;
        var child = Path.Combine(driveRoot, "Miniconda");
        Assert.Equal("Miniconda", PathGuard.RelativeIfBelow(driveRoot, child));
        Assert.Equal("", PathGuard.RelativeIfBelow(driveRoot, driveRoot));
    }
}

public class RegistryGuardTests
{
    [Theory]
    [InlineData(@"HKCU\Software\Notepad++")]
    [InlineData(@"HKEY_CURRENT_USER\Software\VideoLAN\VLC")]
    [InlineData(@"HKLM\SOFTWARE\WOW6432Node\PuTTY")]
    [InlineData(@"HKCR\.txt\OpenWithProgids")]
    [InlineData(@"HKCR\Applications\notepad++.exe")]
    [InlineData(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\Notepad++")]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\RunMRU")]
    public void ProgramKeysAreAllowed(string key) => Assert.True(RegistryGuard.IsAllowed(key, out _), key);

    [Theory]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce")]
    [InlineData(@"HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run\Evil")]
    [InlineData(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon")]
    [InlineData(@"HKLM\Software\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\sethc.exe")]
    [InlineData(@"HKLM\Software\Microsoft\Windows NT\CurrentVersion\Windows")]
    [InlineData(@"HKLM\Software\Policies\Microsoft\Windows Defender")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Services\Evil")]
    [InlineData(@"HKU\.DEFAULT\Software\Foo")]
    [InlineData(@"HKCR\exefile\shell\open\command")]
    [InlineData(@"HKCR\*\shell\evil")]
    [InlineData(@"HKCR\.exe")]
    [InlineData(@"HKCU\Software\..\SYSTEM")]
    public void DangerousKeysAreBlocked(string key)
    {
        Assert.False(RegistryGuard.IsAllowed(key, out var reason), key);
        Assert.NotEmpty(reason);
    }

    [Fact]
    public void NormalizeShortensHiveNames() =>
        Assert.Equal(@"HKLM\Software\Foo", RegistryGuard.Normalize(@"HKEY_LOCAL_MACHINE\Software\Foo\"));
}

public class CommandGuardTests
{
    [Fact]
    public void WingetArgumentsAreExactAndFromWingetSource()
    {
        var args = CommandGuard.WingetInstallArguments("Notepad++.Notepad++");
        Assert.Contains("--exact", args);
        Assert.Equal("winget", args[args.ToList().IndexOf("--source") + 1]);
        Assert.Equal("Notepad++.Notepad++", args[args.ToList().IndexOf("--id") + 1]);
    }

    [Theory]
    [InlineData("Foo")]
    [InlineData("Foo.Bar --override evil")]
    [InlineData("Foo.Bar;calc")]
    [InlineData("")]
    public void InvalidWingetIdsAreRejected(string id)
    {
        Assert.False(CommandGuard.IsValidWingetId(id));
        Assert.Throws<UnsafePackageException>(() => CommandGuard.WingetInstallArguments(id));
    }

    [Fact]
    public void CommandsMustLieInsideInstallFolder()
    {
        Assert.True(CommandGuard.IsInsideInstall(@"bin\service.exe"));
        Assert.False(CommandGuard.IsInsideInstall(@"..\..\Windows\System32\cmd.exe"));
        Assert.False(CommandGuard.IsInsideInstall(null));
    }
}
