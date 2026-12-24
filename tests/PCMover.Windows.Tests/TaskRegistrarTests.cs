using System.Runtime.InteropServices;
using PCMover.Windows;

namespace PCMover.Windows.Tests;

/// <summary>TEMP belongs to the whole process, so no other test may run beside the ones that change it.</summary>
[CollectionDefinition("TEMP", DisableParallelization = true)]
public sealed class TempCollection;

/// <summary>
/// Registers real tasks, without a trigger and with a command that does not exist, in a folder of the Task Scheduler
/// that only this test uses, and removes exactly those again. TEMP names a folder that does not exist: a task that went
/// through a file there (audit P-6) could not be registered.
/// </summary>
[Collection("TEMP")]
public sealed class TaskRegistrarTests : IDisposable
{
    private const string Command = @"C:\PCMoverTest\none.exe";
    private readonly string _folder = $@"\PCMoverTest-{Guid.NewGuid():N}";
    private readonly Dictionary<string, string?> _temp = new() { ["TMP"] = null, ["TEMP"] = null };
    private readonly dynamic _service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;

    public TaskRegistrarTests()
    {
        _service.Connect();
        var nowhere = Path.Combine(Path.GetTempPath(), $"pcmover-nowhere-{Guid.NewGuid():N}");
        foreach (var name in _temp.Keys)
        {
            _temp[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, nowhere);
        }
    }

    public void Dispose()
    {
        foreach (var (name, value) in _temp)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
        if (Folder() is { } folder)
        {
            foreach (var name in new[] { "Updater", "Other" })
            {
                if (Find(name) is not null)
                {
                    folder.DeleteTask(name, 0);
                }
            }
            _service.GetFolder(@"\").DeleteFolder(_folder[1..], 0);
        }
        Marshal.FinalReleaseComObject(_service);
    }

    [Fact]
    public async Task TaskIsRegisteredWithoutAFile()
    {
        Assert.Null(await Register("Updater", Xml(Command)));

        var task = Find("Updater")!;
        Assert.Equal(Command, (string)task.Definition.Actions.Item(1).Path);
        // Account and logon type as schtasks sets them for a task without an account: the user who imports.
        Assert.Equal(Environment.UserName, ((string)task.Definition.Principal.UserId).Split('\\')[^1], ignoreCase: true);
        Assert.Equal(3, (int)task.Definition.Principal.LogonType);
        Assert.True((bool)task.Enabled);
    }

    [Fact]
    public async Task ExistingTaskIsReplacedOnlyOnRequest()
    {
        Assert.Null(await Register("Updater", Xml(Command)));

        Assert.Contains("gibt es schon", await Register("Updater", Xml(@"C:\PCMoverTest\two.exe")), StringComparison.Ordinal);
        Assert.Equal(Command, (string)Find("Updater")!.Definition.Actions.Item(1).Path);

        Assert.Null(await Register("Updater", Xml(@"C:\PCMoverTest\two.exe"), replace: true));
        Assert.Equal(@"C:\PCMoverTest\two.exe", (string)Find("Updater")!.Definition.Actions.Item(1).Path);
    }

    [Fact]
    public async Task ProblemIsAReasonAndNoCrash()
    {
        Assert.Null(await Register("Other", Xml(Command)));

        Assert.NotEqual("", Assert.IsType<string>(await Register("Updater", "<Task><Foo/></Task>")).Trim());
        Assert.Null(Find("Updater"));
    }

    [Fact]
    public async Task CanceledImportRegistersNothing()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TaskRegistrar.RegisterAsync($@"{_folder}\Updater", Xml(Command), replace: false, new CancellationToken(canceled: true)));
        Assert.Null(Folder());
    }

    private Task<string?> Register(string name, string xml, bool replace = false) =>
        TaskRegistrar.RegisterAsync($@"{_folder}\{name}", xml, replace, CancellationToken.None);

    private static string Xml(string command) =>
        $"""<?xml version="1.0" encoding="UTF-16"?><Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Actions><Exec><Command>{command}</Command></Exec></Actions></Task>""";

    private dynamic? Folder()
    {
        try
        {
            return _service.GetFolder(_folder);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private dynamic? Find(string name)
    {
        try
        {
            return Folder()?.GetTask(name);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
