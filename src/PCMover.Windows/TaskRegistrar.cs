using System.Runtime.InteropServices;

namespace PCMover.Windows;

/// <summary>
/// Registers a scheduled task from its text in memory, via the Windows COM object Schedule.Service. schtasks takes a
/// task only as a file, and a file could be exchanged between the package check and the registration (audit P-6).
/// </summary>
internal static class TaskRegistrar
{
    private const int TaskCreate = 2;
    private const int TaskCreateOrUpdate = 6;

    // TASK_LOGON_NONE: account and logon type come from the XML, as with "schtasks /create /xml".
    private const int LogonFromXml = 0;

    private const int AlreadyExists = unchecked((int)0x800700B7);

    /// <param name="path">Folder and name, e.g. \Vendor\Updater; missing folders are created.</param>
    /// <returns>Null if the task is registered, otherwise the reason why not.</returns>
    public static async Task<string?> RegisterAsync(string path, string xml, bool replace, CancellationToken token)
    {
        try
        {
            await Task.Run(() => Register(path, xml, replace), token).WaitAsync(TimeSpan.FromMinutes(1), token).ConfigureAwait(false);
            return null;
        }
        catch (TimeoutException)
        {
            return "die Aufgabenplanung antwortet nicht";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex.HResult == AlreadyExists ? "eine Aufgabe mit diesem Namen gibt es schon" : ex.Message.Trim();
        }
    }

    private static void Register(string path, string xml, bool replace)
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("die Aufgabenplanung ist nicht verfügbar");
        dynamic service = Activator.CreateInstance(type)!;
        try
        {
            service.Connect();
            service.GetFolder(@"\").RegisterTask(path, xml, replace ? TaskCreateOrUpdate : TaskCreate, null, null, LogonFromXml, null);
        }
        finally
        {
            Marshal.FinalReleaseComObject(service);
        }
    }
}
