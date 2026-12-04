using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Windows;

public sealed record ShortcutFile(KnownRoot Root, string Path, string RelativePath);

public sealed record ScheduledTaskInfo(string Name, string Folder, string Xml, IReadOnlyList<string> Executables);

/// <summary>Shortcuts (.lnk) and scheduled tasks, read via the Windows COM objects WScript.Shell and Schedule.Service.</summary>
public static partial class ShellItems
{
    private static readonly KnownRoot[] ShortcutRoots = [KnownRoot.StartMenu, KnownRoot.CommonStartMenu, KnownRoot.Desktop, KnownRoot.CommonDesktop];

    /// <summary>Shortcuts whose name mentions the program or whose target lies in its install folder.</summary>
    public static List<ShortcutFile> FindShortcuts(ProgramKeywords keywords, string? installLocation)
    {
        var result = new List<ShortcutFile>();
        dynamic? shell = CreateCom("WScript.Shell");
        try
        {
            foreach (var root in ShortcutRoots)
            {
                var folder = WindowsRoots.Resolve(root);
                if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                {
                    continue;
                }
                var options = new EnumerationOptions { RecurseSubdirectories = root is KnownRoot.StartMenu or KnownRoot.CommonStartMenu, IgnoreInaccessible = true };
                foreach (var link in Directory.EnumerateFiles(folder, "*.lnk", options))
                {
                    var match = keywords.MentionedIn(link);
                    if (!match && installLocation is not null && shell is not null)
                    {
                        try
                        {
                            string target = shell.CreateShortcut(link).TargetPath;
                            match = target.Length > 0 && PathGuard.RelativeIfBelow(installLocation, target) is not null;
                        }
                        catch (COMException)
                        {
                            // Broken shortcut.
                        }
                    }
                    if (match)
                    {
                        result.Add(new ShortcutFile(root, link, Path.GetRelativePath(folder, link)));
                    }
                }
            }
        }
        finally
        {
            if (shell is not null)
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
        return result;
    }

    /// <summary>All scheduled tasks outside \Microsoft\ with their XML and executables.</summary>
    public static List<ScheduledTaskInfo> ReadTasks()
    {
        var result = new List<ScheduledTaskInfo>();
        dynamic? service = CreateCom("Schedule.Service");
        if (service is null)
        {
            return result;
        }
        try
        {
            service.Connect();
            Walk(service.GetFolder("\\"), result);
        }
        catch (COMException)
        {
            // Task Scheduler not reachable: no tasks.
        }
        finally
        {
            Marshal.FinalReleaseComObject(service);
        }
        return result;
    }

    private static void Walk(dynamic folder, List<ScheduledTaskInfo> result)
    {
        string path = folder.Path;
        if (path.StartsWith(@"\Microsoft", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        foreach (dynamic task in folder.GetTasks(1))
        {
            try
            {
                string xml = task.Xml;
                var executables = new List<string>();
                foreach (dynamic action in task.Definition.Actions)
                {
                    if ((int)action.Type == 0)
                    {
                        executables.Add(Environment.ExpandEnvironmentVariables(((string)action.Path).Trim('"')));
                    }
                }
                result.Add(new ScheduledTaskInfo((string)task.Name, path.EndsWith('\\') ? path : path + "\\", xml, executables));
            }
            catch (COMException)
            {
                // Task without access rights.
            }
        }
        foreach (dynamic child in folder.GetFolders(0))
        {
            Walk(child, result);
        }
    }

    /// <summary>
    /// Makes a task XML from another PC registrable here: drops the user ID of the source PC (the task then runs as
    /// the importing user) and returns UTF-16 text as schtasks expects.
    /// </summary>
    public static string PrepareTaskXmlForImport(string xml) => UserIdElement().Replace(xml, "");

    [GeneratedRegex(@"<UserId>[^<]*</UserId>\s*", RegexOptions.IgnoreCase)]
    private static partial Regex UserIdElement();

    private static object? CreateCom(string progId)
    {
        var type = Type.GetTypeFromProgID(progId);
        return type is null ? null : Activator.CreateInstance(type);
    }
}
