using PCMover.Core.Safety;

namespace PCMover.Core.Tests;

/// <summary>Rights in the XML of a scheduled task, on both ways into the import: packaged program and external command.</summary>
public sealed class TaskRightsTests
{
    private const string Install = @"C:\Program Files\TestApp";
    private static readonly HashSet<string> Packaged = new(StringComparer.OrdinalIgnoreCase) { "app.exe" };

    private static string Xml(string principal, string rest = "") =>
        $"""<?xml version="1.0" encoding="UTF-16"?><Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">{rest}<Principals><Principal id="Author">{principal}</Principal></Principals><Actions Context="Author"><Exec><Command>{Install}\app.exe</Command></Exec></Actions></Task>""";

    /// <summary>Both ways must clean the same; the result is the XML of the way for packaged programs.</summary>
    private static (string Xml, string Rights) Prepare(string xml)
    {
        List<string> rights = [], externalRights = [];
        var prepared = PackageRules.PrepareTaskXml(xml, Install, Install, Packaged, rights);
        var external = TaskRights.Prepare(xml, externalRights);
        Assert.NotNull(prepared);
        Assert.NotNull(external);
        Assert.Equal(prepared.Replace("\"", ""), external.Replace("\"", ""));
        Assert.Equal(rights, externalRights);
        return (prepared, string.Join(", ", rights));
    }

    [Theory]
    [InlineData("<RegistrationInfo><SecurityDescriptor>D:(A;;FA;;;WD)</SecurityDescriptor><Author>Foo</Author></RegistrationInfo>")]
    [InlineData("<RegistrationInfo><SecurityDescriptor a=\"1\">D:(A;;FA;;;WD)</SecurityDescriptor><Author>Foo</Author></RegistrationInfo>")]
    [InlineData("<t:RegistrationInfo xmlns:t=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><t:SecurityDescriptor>D:(A;;FA;;;WD)</t:SecurityDescriptor><t:Author>Foo</t:Author></t:RegistrationInfo>")]
    public void WhoMayChangeTheTaskNeverComesFromThePackage(string info)
    {
        var (xml, rights) = Prepare(Xml("", info));

        Assert.DoesNotContain("SecurityDescriptor", xml);
        Assert.DoesNotContain("D:(A", xml);
        Assert.Contains("Author>Foo<", xml);
        Assert.Equal("", rights);
    }

    // Without its account the task would run as the importing admin.
    [Theory]
    [InlineData("S-1-5-18", "S-1-5-18", "als LocalSystem")]
    [InlineData("S-1-5-19", "S-1-5-19", @"als NT AUTHORITY\LocalService")]
    [InlineData(" s-1-5-20 ", "S-1-5-20", @"als NT AUTHORITY\NetworkService")]
    [InlineData("SYSTEM", "S-1-5-18", "als LocalSystem")]
    [InlineData(@"NT AUTHORITY\SYSTEM", "S-1-5-18", "als LocalSystem")]
    [InlineData("LOCAL SERVICE", "S-1-5-19", @"als NT AUTHORITY\LocalService")]
    [InlineData(@"NT AUTHORITY\NETWORK SERVICE", "S-1-5-20", @"als NT AUTHORITY\NetworkService")]
    public void BuiltInAccountsStayAndAreNamed(string account, string sid, string expected)
    {
        var (xml, rights) = Prepare(Xml($"<UserId>{account}</UserId>"));

        Assert.Contains($"<UserId>{sid}</UserId>", xml);
        Assert.Equal(expected, rights);
    }

    [Theory]
    [InlineData("S-1-5-21-1-2-3-500")]
    [InlineData("S-1-12-1-1-2-3-4")]
    [InlineData(@"OLDPC\Chris")]
    [InlineData("Chris")]
    [InlineData("")]
    public void AUserOfTheSourcePcGoesWithoutANote(string account)
    {
        var (xml, rights) = Prepare(Xml($"<UserId>{account}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel>"));

        Assert.DoesNotContain("UserId", xml);
        Assert.Contains("<LogonType>InteractiveToken</LogonType>", xml);
        Assert.Equal("", rights);
    }

    [Theory]
    [InlineData(@"NT SERVICE\FooSvc")]
    [InlineData("S-1-5-80-1-2-3-4-5")]
    [InlineData(@"NT-AUTORITÄT\Lokaler Dienst")]
    public void AServiceAccountThatGoesIsNamed(string account)
    {
        var (xml, rights) = Prepare(Xml($"<UserId>{account}</UserId>"));

        Assert.DoesNotContain("UserId", xml);
        Assert.Equal($"als importierender Benutzer statt unter dem Dienstkonto „{account}“", rights);
    }

    [Theory]
    [InlineData("<RunLevel>HighestAvailable</RunLevel>", "mit höchsten Rechten")]
    [InlineData("<GroupId>S-1-5-32-544</GroupId>", "für die Gruppe „Administratoren“")]
    [InlineData("<GroupId>VORDEFINIERT\\Be\nnutzer</GroupId>", "für die Gruppe „VORDEFINIERT\\Benutzer“")]
    [InlineData("<UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel>", "als LocalSystem, mit höchsten Rechten")]
    public void OtherRightsStayAndAreNamed(string principal, string expected)
    {
        var (xml, rights) = Prepare(Xml(principal));

        Assert.Contains(principal, xml.ReplaceLineEndings("\n"));
        Assert.Equal(expected, rights);
    }

    [Fact]
    public void AnAccountInATriggerGoesAlsoABuiltInOne()
    {
        var (xml, rights) = Prepare(Xml("", "<Triggers><LogonTrigger><UserId>S-1-5-18</UserId></LogonTrigger></Triggers>"));

        Assert.DoesNotContain("UserId", xml);
        Assert.Equal("", rights);
    }

    [Theory]
    [InlineData("<UserId>S-1-5-18<UserId>S-1-5-19</UserId></UserId>")]
    [InlineData("<UserId><UserId>S-1-5-18</UserId></UserId>")]
    public void NestedAccountsAreNoCrash(string principal) =>
        Assert.DoesNotContain("S-1-5-19", TaskRights.Prepare(Xml(principal)));

    // The import then asks the way for external commands; the report must not name the rights twice.
    [Fact]
    public void ARefusedTaskNamesNoRights()
    {
        var rights = new List<string>();

        Assert.Null(PackageRules.PrepareTaskXml(Xml("<RunLevel>HighestAvailable</RunLevel>"), Install, Install, ["other.exe"], rights));
        Assert.Empty(rights);
    }

    [Fact]
    public void TextThatIsNoXmlIsRefused() => Assert.Null(TaskRights.Prepare("kein xml"));
}
