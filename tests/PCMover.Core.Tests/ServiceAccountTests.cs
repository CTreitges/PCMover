using System.Text.Json;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Safety;

namespace PCMover.Core.Tests;

public class ServiceAccountTests
{
    [Theory]
    [InlineData("LocalSystem", "LocalSystem")]
    [InlineData(@".\LocalSystem", "LocalSystem")]
    [InlineData(@"nt authority\system", "LocalSystem")]
    [InlineData(@"NT AUTHORITY\LocalService", @"NT AUTHORITY\LocalService")]
    [InlineData(@"NT Authority\LOCAL SERVICE", @"NT AUTHORITY\LocalService")]
    [InlineData(@"NT AUTHORITY\NetworkService", @"NT AUTHORITY\NetworkService")]
    [InlineData(@"NT AUTHORITY\Network Service", @"NT AUTHORITY\NetworkService")]
    [InlineData(@"nt service\foosvc", @"NT SERVICE\FooSvc")]
    public void AccountsWithoutAPasswordAreKept(string account, string expected) =>
        Assert.Equal(expected, ServiceAccounts.Transferable(account, "FooSvc"));

    [Theory]
    [InlineData(@".\backup")]
    [InlineData(@"FIRMA\dienst")]
    [InlineData("dienst@firma.example")]
    [InlineData(@"FIRMA\gmsa$")]
    // The virtual account of another service would give this one its rights.
    [InlineData(@"NT SERVICE\OtherSvc")]
    [InlineData(@"NT AUTHORITY\Unknown")]
    [InlineData("")]
    [InlineData(null)]
    public void EveryOtherAccountIsRefusedNotReplaced(string? account) =>
        Assert.Null(ServiceAccounts.Transferable(account, "FooSvc"));

    [Fact]
    public async Task AServiceNamedTwiceIsRejected()
    {
        var package = Directory.CreateTempSubdirectory("pcmover-services-");
        try
        {
            var manifest = new PackageManifest
            {
                ProgramName = "Foo",
                Services = [new ServiceEntry { Name = "FooSvc", Account = @".\backup" }, new ServiceEntry { Name = "foosvc", Account = ServiceAccounts.LocalSystem }],
            };

            var report = await PackageVerifier.VerifyAsync(package.FullName, manifest, EmptyPc.Resolve, null, CancellationToken.None);

            Assert.Contains(report.Errors, e => e.Contains("foosvc steht mehrfach"));
        }
        finally
        {
            package.Delete(recursive: true);
        }
    }

    [Fact]
    public void AccountTravelsInTheManifestAndIsMissingInOlderOnes()
    {
        var json = JsonSerializer.Serialize(new ServiceEntry { Name = "FooSvc", Account = ServiceAccounts.LocalService }, ManifestStore.JsonOptions);
        Assert.Equal(ServiceAccounts.LocalService, JsonSerializer.Deserialize<ServiceEntry>(json, ManifestStore.JsonOptions)!.Account);
        Assert.Null(JsonSerializer.Deserialize<ServiceEntry>("""{ "name": "FooSvc" }""", ManifestStore.JsonOptions)!.Account);
    }
}
