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

    // Schedule.Service by its ID: the name could be given to another class in the user's part of the registry.
    private static readonly Guid ScheduleService = new("0f87369f-a4e5-4cfc-bd3e-73e6154572dd");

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
            // The call cannot be taken back; it may still succeed.
            return "die Aufgabenplanung antwortet nicht. Bitte dort nachsehen, ob es die Aufgabe gibt";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ex.HResult == AlreadyExists ? "eine Aufgabe mit diesem Namen gibt es schon" : $"{ex.Message.Trim()} (0x{ex.HResult:X8})";
        }
    }

    private static void Register(string path, string xml, bool replace)
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromCLSID(ScheduleService, throwOnError: true)!)!;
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
