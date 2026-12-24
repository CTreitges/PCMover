using Microsoft.Win32;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Safety;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>
/// Audit P-4: a service keeps its account or is not created. These tests create no service; the E2E run moves a real
/// one that runs as LocalService (tests/e2e/setup-source.ps1, import.ps1).
/// </summary>
public class ServiceAccountTests
{
    [Fact]
    public void TheAccountReachesTheCreateCommand()
    {
        var service = new ServiceEntry { Name = "FooSvc", DisplayName = "Foo", StartMode = "auto", Account = @"NT AUTHORITY\LOCAL SERVICE" };

        var (account, note) = WindowsImporter.AccountFor(service);

        Assert.Null(note);
        Assert.Equal(ServiceAccounts.LocalService, account);
        Assert.Equal(
            ["create", "FooSvc", "binPath=", @"""C:\Foo\svc.exe""", "start=", "auto", "DisplayName=", "Foo", "obj=", @"NT AUTHORITY\LocalService"],
            WindowsImporter.CreateArguments(service, @"""C:\Foo\svc.exe""", account!));
    }

    [Fact]
    public void AServiceWithAnOwnAccountIsNotCreatedAndNamed()
    {
        var (account, note) = WindowsImporter.AccountFor(new ServiceEntry { Name = "FooSvc", Account = @".\backup" });

        Assert.Null(account);
        Assert.Contains("FooSvc nicht angelegt", note);
        Assert.Contains(@".\backup", note);
    }

    [Fact]
    public void HiddenCharactersOfThePackageDoNotReachTheReport()
    {
        const string odd = "a\r\nb\u202Ec\u2028d";

        var (_, note) = WindowsImporter.AccountFor(new ServiceEntry { Name = "FooSvc", Account = odd });
        var outcome = new ImportOutcome("Foo", ConflictChoice.Install, false, 0, 0, 0, [odd], [odd], "");

        Assert.Contains("„abcd“", note);
        Assert.Equal(["a??b?c?d"], outcome.Notes);
        Assert.Equal(["a??b?c?d"], outcome.BlockedRegistryKeys);
    }

    [Fact]
    public void AnOlderPackageWithoutAnAccountIsNamedInTheReport()
    {
        var (account, note) = WindowsImporter.AccountFor(new ServiceEntry { Name = "FooSvc" });

        Assert.Equal(ServiceAccounts.LocalSystem, account);
        Assert.Contains("läuft als LocalSystem", note);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("LocalSystem")]
    public void AUserServiceDoesNotBecomeASystemService(string? account)
    {
        var (created, note) = WindowsImporter.AccountFor(new ServiceEntry { Name = "FooSvc", ServiceType = 0x50, Account = account });

        Assert.Null(created);
        Assert.Contains("angemeldeter Benutzer", note);
    }

    // The whole step with every kind of service; sc.exe is replaced by a list of its calls.
    [Fact]
    public async Task OnlyServicesWithATransferableAccountAreCreated()
    {
        var id = Guid.NewGuid().ToString("N");
        string own = "PCMoverOwn" + id, user = "PCMoverUser" + id, local = "PCMoverLocal" + id, old = "PCMoverOld" + id, failing = "PCMoverFail" + id;
        var manifest = new PackageManifest
        {
            Services =
            [
                new ServiceEntry { Name = own, ExecutableRelativeToInstall = "svc.exe", Account = ".\\back\nup", StartMode = "auto" },
                new ServiceEntry { Name = user, ExecutableRelativeToInstall = "svc.exe", Account = "LocalSystem", ServiceType = 0x60 },
                new ServiceEntry { Name = local, ExecutableRelativeToInstall = "svc.exe", Account = ServiceAccounts.LocalService, StartMode = "auto" },
                new ServiceEntry { Name = old, ExecutableRelativeToInstall = "svc.exe" },
                new ServiceEntry { Name = failing, ExecutableRelativeToInstall = "svc.exe" },
            ],
        };
        var calls = new List<string>();
        var notes = new List<string>();
        using var log = new OperationLog(null);

        await WindowsImporter.CreateServicesAsync(manifest, @"C:\Foo", [], new ImportOptions(), log, notes, (arguments, _) =>
        {
            calls.Add(string.Join(' ', arguments));
            return Task.FromResult(new ProcessResult(arguments[1] == failing ? 5 : 0, ""));
        }, CancellationToken.None);

        Assert.Equal(
            [
                $@"create {local} binPath= ""C:\Foo\svc.exe"" start= auto DisplayName= {local} obj= NT AUTHORITY\LocalService",
                $"start {local}",
                $@"create {old} binPath= ""C:\Foo\svc.exe"" start= demand DisplayName= {old} obj= LocalSystem",
                $@"create {failing} binPath= ""C:\Foo\svc.exe"" start= demand DisplayName= {failing} obj= LocalSystem",
            ],
            calls);
        Assert.Collection(notes,
            n => Assert.Contains($@"{own} nicht angelegt: Er lief unter dem Konto „.\backup“", n),
            n => Assert.Contains($"{user} nicht angelegt", n),
            // C:\Foo is a folder every user can change (ProgramPlacesTests).
            n => Assert.EndsWith(": " + local, n),
            n => Assert.Contains($"{old}: Das Paket nennt kein Konto", n),
            n => Assert.EndsWith(": " + old, n),
            n => Assert.Contains($"{failing} nicht angelegt (sc 5)", n));
        Assert.Contains(log.Lines, l => l.Contains(own) && l.Contains("Konto nicht übertragbar"));
        Assert.Contains(log.Lines, l => l.Contains(local) && l.Contains("LocalService"));
    }

    [Fact]
    public void AServiceWithoutAnAccountRunsAsLocalSystem()
    {
        using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services")!;
        var name = services.GetSubKeyNames().First(n =>
        {
            using var key = services.OpenSubKey(n);
            return key?.GetValue("ImagePath") is string && key.GetValue("ObjectName") is null;
        });

        Assert.Equal(ServiceAccounts.LocalSystem, ServiceScanner.ReadAll().Single(s => s.Name == name).Account);
    }

    // Read only: services every Windows has.
    [Theory]
    [InlineData("Schedule", "LocalSystem")]
    [InlineData("EventLog", @"NT AUTHORITY\LocalService")]
    [InlineData("Dnscache", @"NT AUTHORITY\NetworkService")]
    public void TheScannerReadsTheAccount(string name, string account)
    {
        var service = ServiceScanner.ReadAll().Single(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(account, ServiceAccounts.Transferable(service.Account, service.Name));
    }

    [Fact]
    public void TheExportTakesTheAccountAlong()
    {
        // Only named, not created: the plan does not look into the folder. A temp folder would be no install folder.
        var install = Path.Combine(WindowsRoots.Resolve(KnownRoot.ProgramFiles), "PCMoverAccountTest");
        var service = new ServiceInfo("FooSvc", "Foo", Path.Combine(install, "svc.exe"), null, 16, 2, ServiceAccounts.NetworkService);
        var program = new ProgramInfo { Name = "PCMover Account Test", InstallLocation = install, InstallLocationExists = true };

        var plan = new WindowsExporter([service], []).BuildPlan(program);

        Assert.Equal(ServiceAccounts.NetworkService, Assert.Single(plan.Manifest.Services).Account);
    }
}
