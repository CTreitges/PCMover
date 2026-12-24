using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>The import step for scheduled tasks; the Task Scheduler is replaced by a list of what it gets.</summary>
public sealed class TaskImportTests
{
    private const string Install = @"C:\Program Files\TestApp";

    private static string Xml(string principal, string command = Install + @"\app.exe") =>
        $"""<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><RegistrationInfo><SecurityDescriptor>D:(A;;FA;;;WD)</SecurityDescriptor></RegistrationInfo><Principals><Principal>{principal}</Principal></Principals><Actions><Exec><Command>{command}</Command></Exec></Actions></Task>""";

    [Fact]
    public async Task RightsOfATaskAreCleanedAndNamedInTheReport()
    {
        var xml = new Dictionary<string, string>
        {
            ["Plain"] = Xml("<UserId>S-1-5-21-1-2-3-500</UserId>"),
            ["Service"] = Xml("<UserId>S-1-5-19</UserId>"),
            ["Highest"] = Xml("<RunLevel>HighestAvailable</RunLevel>"),
            ["Refused"] = Xml("<UserId>S-1-5-18</UserId>"),
            ["External"] = Xml("<RunLevel>HighestAvailable</RunLevel>", @"C:\Windows\System32\cmd.exe"),
            ["Broken"] = "kein xml",
        };
        var manifest = new PackageManifest { InstallLocation = Install, ScheduledTasks = [.. xml.Keys.Select(n => new TaskEntry { Name = n, TaskPath = "\\", XmlFile = n + ".xml" })] };
        var labels = manifest.ScheduledTasks.ToDictionary(t => t.Name, PackageVerifier.Report.TaskLabel);
        var registered = new Dictionary<string, string>();
        var notes = new List<string>();
        using var log = new OperationLog(null);

        await WindowsImporter.RegisterTasksAsync(xml.ToDictionary(x => labels[x.Key], x => x.Value), ["app.exe"], manifest, Install, [labels["External"], labels["Broken"]],
            ConflictChoice.Skip, new ImportOptions { AllowExternalCommands = true }, log, notes, (path, text, _, _) =>
            {
                registered.Add(path, text);
                return Task.FromResult(path == @"\Refused" ? "Zugriff verweigert" : null);
            }, CancellationToken.None);

        Assert.Equal([@"\Plain", @"\Service", @"\Highest", @"\Refused", @"\External"], registered.Keys);
        Assert.All(registered.Values, text => Assert.DoesNotContain("SecurityDescriptor", text));
        Assert.DoesNotContain("UserId", registered[@"\Plain"]);
        Assert.Contains("<UserId>S-1-5-19</UserId>", registered[@"\Service"]);
        Assert.Equal(
            [
                @"Aufgabe läuft als NT AUTHORITY\LocalService: Service",
                "Aufgabe läuft mit höchsten Rechten: Highest",
                "Aufgabe Refused nicht angelegt: Zugriff verweigert",
                "Aufgabe läuft mit höchsten Rechten: External",
                "Aufgabe Broken nicht angelegt: Die Beschreibung der Aufgabe ist nicht lesbar",
            ],
            notes);
    }
}
