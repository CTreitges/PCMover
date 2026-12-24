using PCMover.Core.Model;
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
    public void AnOlderPackageWithoutAnAccountIsNamedInTheReport()
    {
        var (account, note) = WindowsImporter.AccountFor(new ServiceEntry { Name = "FooSvc" });

        Assert.Equal(ServiceAccounts.LocalSystem, account);
        Assert.Contains("läuft als LocalSystem", note);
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
        var install = Directory.CreateTempSubdirectory("pcmover-account-");
        try
        {
            var service = new ServiceInfo("FooSvc", "Foo", Path.Combine(install.FullName, "svc.exe"), null, 16, 2, ServiceAccounts.NetworkService);
            var program = new ProgramInfo { Name = "PCMover Account Test", InstallLocation = install.FullName, InstallLocationExists = true };

            var plan = new WindowsExporter([service], []).BuildPlan(program);

            Assert.Equal(ServiceAccounts.NetworkService, Assert.Single(plan.Manifest.Services).Account);
        }
        finally
        {
            install.Delete(recursive: true);
        }
    }
}
