using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Safety;

namespace PCMover.Core.Tests;

/// <summary>
/// N1 (review round 3): the program name comes from the package, so a package that calls itself "Vulkan" or "Chrome"
/// must not reach keys through which other programs load code.
/// </summary>
public sealed class RegistryRootTests : IDisposable
{
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("pcmover-n1-");

    public void Dispose()
    {
        try
        {
            _work.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Temp folder.
        }
    }

    // The package names itself so that the root fits: what the import would write is the list without the blocked keys.
    [Theory]
    [InlineData("Vulkan", @"HKCU\Software\Khronos\Vulkan", @"HKCU\Software\Khronos\Vulkan\ImplicitLayers")]
    [InlineData("Vulkan", @"HKLM\Software\Khronos\Vulkan", @"HKLM\Software\Khronos\Vulkan\ExplicitLayers")]
    [InlineData("OpenCL", @"HKLM\Software\WOW6432Node\Khronos\OpenCL", @"HKLM\Software\WOW6432Node\Khronos\OpenCL\Vendors")]
    [InlineData("Khronos", @"HKCU\Software\Khronos", @"HKCU\Software\Khronos\OpenXR\1")]
    [InlineData("Chrome", @"HKCU\Software\Google\Chrome", @"HKCU\Software\Google\Chrome\NativeMessagingHosts\evil")]
    [InlineData("Chrome", @"HKLM\Software\WOW6432Node\Google\Chrome", @"HKLM\Software\WOW6432Node\Google\Chrome\Extensions\abc")]
    [InlineData("Mozilla", @"HKCU\Software\Mozilla", @"HKCU\Software\Mozilla\NativeMessagingHosts\evil")]
    [InlineData("Mozilla", @"HKCU\Software\Mozilla", @"HKCU\Software\Mozilla\Firefox\Extensions")]
    [InlineData("Brave-Browser", @"HKCU\Software\BraveSoftware\Brave-Browser", @"HKCU\Software\BraveSoftware\Brave-Browser\Extensions\abc")]
    [InlineData("NativeMessagingHosts", @"HKCU\Software\Google\Chrome\NativeMessagingHosts", @"HKCU\Software\Google\Chrome\NativeMessagingHosts\evil")]
    [InlineData("ODBCINST.INI", @"HKLM\Software\ODBC\ODBCINST.INI", @"HKLM\Software\ODBC\ODBCINST.INI\SQL Server")]
    [InlineData("ODBC", @"HKCU\Software\ODBC", @"HKCU\Software\ODBC\ODBC.INI\Kasse")]
    [InlineData("Java Runtime Environment", @"HKLM\Software\JavaSoft\Java Runtime Environment", @"HKLM\Software\JavaSoft\Java Runtime Environment\1.8")]
    [InlineData("dotnet", @"HKLM\Software\dotnet", @"HKLM\Software\dotnet\Setup\InstalledVersions\x64")]
    [InlineData("MediaSDK", @"HKCU\Software\Intel\MediaSDK", @"HKCU\Software\Intel\MediaSDK\Dispatch\1")]
    [InlineData("Mozilla", @"HKCU\Software\Mozilla", @"HKCU\Software\Mozilla\PKCS11Modules\evil")]
    [InlineData("ASIO", @"HKLM\Software\ASIO", @"HKLM\Software\ASIO\Driver")]
    [InlineData("VST", @"HKCU\Software\VST", @"HKCU\Software\VST\Sub")]
    [InlineData("MozillaPlugins", @"HKCU\Software\MozillaPlugins", @"HKCU\Software\MozillaPlugins\@evil")]
    [InlineData("LibreWolf", @"HKCU\Software\LibreWolf", @"HKCU\Software\LibreWolf\NativeMessagingHosts\evil")]
    [InlineData("Chromium", @"HKCU\Software\Chromium", @"HKCU\Software\Chromium\Extensions\abc")]
    [InlineData("Vivaldi", @"HKCU\Software\Vivaldi", @"HKCU\Software\Vivaldi\Extensions\abc")]
    [InlineData("Opera Software", @"HKCU\Software\Opera Software", @"HKCU\Software\Opera Software\Extensions\abc")]
    [InlineData("Yandex", @"HKCU\Software\Yandex", @"HKCU\Software\Yandex\YandexBrowser\Extensions\abc")]
    // The registry does not distinguish case.
    [InlineData("vulkan", @"hkcu\SOFTWARE\KHRONOS\VULKAN", @"HKCU\SOFTWARE\KHRONOS\VULKAN\IMPLICITLAYERS")]
    [InlineData("mediasdk", @"HKCU\software\INTEL\mediasdk", @"HKCU\software\INTEL\mediasdk\Dispatch")]
    [InlineData("Chrome", @"HKCU\software\google\chrome", @"HKCU\software\google\chrome\nativemessaginghosts\evil")]
    [InlineData("Mozilla", @"HKCU\Software\mozilla", @"HKCU\Software\mozilla\firefox\EXTENSIONS")]
    // Windows reads a name only up to a NUL character, so this is the key "Extensions".
    [InlineData("Mozilla", @"HKCU\Software\Mozilla", "HKCU\\Software\\Mozilla\\Firefox\\Extensions\0")]
    [InlineData("Mozilla", @"HKCU\Software\Mozilla", "HKCU\\Software\\Mozilla\\Firefox\\Extensions\0x\\y")]
    // Deeper than the export ever goes: a part of another program.
    [InlineData("Plugins", @"HKCU\Software\Foreign\Tool\Plugins", @"HKCU\Software\Foreign\Tool\Plugins\evil")]
    [InlineData("Plugins", @"HKLM\Software\WOW6432Node\Foreign\Tool\Plugins", @"HKLM\Software\WOW6432Node\Foreign\Tool\Plugins\evil")]
    public async Task AFittingNameOpensNoLoadPoint(string programName, string root, string key)
    {
        var report = await Verify(programName, root, key);

        Assert.Contains(key, report.BlockedRegistryKeys);
        Assert.False(RegistryGuard.IsAllowed(key, report.ProgramRegistryRoots, out _), key);
    }

    // Counterpart: roots as the export builds them for real programs keep all their keys.
    [Theory]
    [InlineData("VLC media player", @"HKLM\Software\VideoLAN\VLC", @"HKLM\Software\VideoLAN\VLC\Settings")]
    [InlineData("Notepad++ (64-bit x64)", @"HKLM\Software\Notepad++", @"HKLM\Software\Notepad++\a\b\c")]
    [InlineData("7-Zip 24.08 (x64)", @"HKCU\Software\7-Zip", @"HKCU\Software\7-Zip\FM\Columns")]
    [InlineData("PuTTY release 0.83 (64-bit)", @"HKCU\Software\SimonTatham\PuTTY", @"HKCU\Software\SimonTatham\PuTTY\Sessions\Home")]
    [InlineData("WinMerge 2.16.44.0 x64", @"HKLM\Software\WOW6432Node\Thingamahoochie\WinMerge", @"HKLM\Software\WOW6432Node\Thingamahoochie\WinMerge\Locale")]
    [InlineData("Mozilla Firefox (x64 de)", @"HKLM\Software\Mozilla", @"HKLM\Software\Mozilla\Mozilla Firefox\140.0 (x64 de)\Main")]
    // "Extensions" is a load point of browsers only; other programs keep keys of that name.
    [InlineData("Foo Editor", @"HKCU\Software\Vendor\Foo Editor", @"HKCU\Software\Vendor\Foo Editor\Extensions")]
    [InlineData("KhronosTool", @"HKCU\Software\KhronosTool", @"HKCU\Software\KhronosTool\Vulkan")]
    [InlineData("Driver Assistant", @"HKLM\Software\Intel\Driver Assistant", @"HKLM\Software\Intel\Driver Assistant\MediaSDK")]
    public async Task RealProgramsKeepTheirKeys(string programName, string root, string key)
    {
        var report = await Verify(programName, root, key);

        Assert.Empty(report.BlockedRegistryKeys);
        Assert.True(RegistryGuard.IsAllowed(key, report.ProgramRegistryRoots, out var reason), reason);
    }

    [Theory]
    [InlineData("Foo 1.2", "Foo 1.3", true)]
    [InlineData("7-Zip 24.08 (x64)", "7-Zip 23.01 (x64)", true)]
    [InlineData("7-Zip 24.08 (x64)", "Zip 3.0", false)]
    [InlineData("12.0 Foo", "13.0 Foo", true)]
    [InlineData("Mozilla Firefox (x64 de)", "Mozilla Firefox (x64 en-US)", true)]
    [InlineData("Microsoft 365 - de-de", "Microsoft 365 - de-de", true)]
    [InlineData("Go", "Go", true)]
    [InlineData("Foo", "Adobe Acrobat Reader", false)]
    [InlineData("Microsoft 365 - de-de", "Microsoft Edge", false)]
    [InlineData("Foo 1.3", "\u200EFoo\u202C 1.2", true)]
    [InlineData("Go", "Go\u200E", true)]
    [InlineData("Foo", "\u200E", false)]
    [InlineData("Foo", null, false)]
    [InlineData("Foo", " ", false)]
    public void SameProgramComparesWithoutTheVersion(string packageName, string? targetName, bool same) =>
        Assert.Equal(same, PackageRules.IsSameProgram(packageName, targetName));

    [Theory]
    [InlineData(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\{A}", @"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\{A}")]
    [InlineData(@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Foo\Sub\Key", @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Foo")]
    [InlineData(@"HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Foo", @"HKLM\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Foo")]
    [InlineData(@"HKLM\software\MICROSOFT\windows\currentversion\UNINSTALL\Foo", @"HKLM\software\MICROSOFT\windows\currentversion\UNINSTALL\Foo")]
    [InlineData(@"HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall", null)]
    [InlineData(@"HKCU\Software\Foo\CurrentVersion\Uninstall\Bar", null)]
    public void UninstallEntryIsFoundAlsoFromBelow(string key, string? entry) =>
        Assert.Equal(entry, RegistryGuard.UninstallEntryOf(key));

    private async Task<PackageVerifier.Report> Verify(string programName, string root, string key)
    {
        var package = Directory.CreateDirectory(Path.Combine(_work.FullName, "pkg")).FullName;
        var plan = new ExportPlan
        {
            Manifest = new PackageManifest { ProgramName = programName, RegistryRoots = [root] },
            Registry = new RegistryDump { Keys = [new RegistryKeyDump { Path = key }] },
        };
        var queue = new JobQueue<int>(1);
        using var log = new OperationLog(null);
        await queue.RunAsync([new JobItem<int>(programName, 1, 0)], (_, ctx) => PackageWriter.WriteAsync(plan, package, ctx, log), null, CancellationToken.None);
        return await PackageVerifier.VerifyAsync(package, ManifestStore.Load(package), EmptyPc.Resolve, null, CancellationToken.None);
    }
}
