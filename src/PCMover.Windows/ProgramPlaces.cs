using System.Runtime.InteropServices;
using Microsoft.Win32;
using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Windows;

/// <summary>
/// Who can exchange a program file on this PC. A service or a task with a system account must not run a file from the
/// user profile: without admin rights any program of the user could replace it and would get the rights of the system.
/// </summary>
internal static class ProgramPlaces
{
    internal enum Place
    {
        /// <summary>Windows, Program Files, ProgramData: only an admin changes programs there.</summary>
        Protected,

        /// <summary>Any other folder. Below C:\ and on other drives new folders let every user change files.</summary>
        Open,

        UserProfile,
    }

    /// <summary>The place of a file that a service or a task starts, by every name the way to it has.</summary>
    internal static Place Of(string file) => Of(file, Profiles.Value, ProtectedFolders.Value);

    /// <param name="profiles">Folders of the users; a test gives folders of its own, like the next one.</param>
    internal static Place Of(string file, IReadOnlyCollection<string> profiles, IReadOnlyCollection<string> protectedFolders)
    {
        var place = Place.Protected;
        try
        {
            var path = AsWindowsReadsIt(file);
            // Every junction on the way counts: it may lead into the profile, or lie there and be pointed elsewhere.
            for (var links = 0; links <= PathGuard.MaxLinks; links++)
            {
                if (profiles.Any(folder => PathGuard.RelativeIfBelow(folder, path) is not null))
                {
                    return Place.UserProfile;
                }
                if (!protectedFolders.Any(folder => PathGuard.RelativeIfBelow(folder, path) is not null))
                {
                    place = Place.Open;
                }
                if (PathGuard.FollowFirstLink(path) is not { } next)
                {
                    return place;
                }
                path = LongPath(next);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Where it leads cannot be told, see below.
        }
        return Place.UserProfile;
    }

    /// <summary>Variables filled in, no \\?\ in front, long names. A name without a folder is looked up in System32 first.</summary>
    private static string AsWindowsReadsIt(string file)
    {
        var path = Environment.ExpandEnvironmentVariables(file);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            path = path[4..];
        }
        return LongPath(Path.GetFullPath(path, Environment.SystemDirectory));
    }

    /// <summary>PROGRA~1 becomes Program Files. Parts that do not exist have no short name and stay as they are.</summary>
    private static string LongPath(string path)
    {
        for (var existing = path; existing is not null; existing = Path.GetDirectoryName(existing))
        {
            var buffer = new char[32768];
            var length = GetLongPathName(existing, buffer, buffer.Length);
            if (length > 0 && length < buffer.Length)
            {
                return new string(buffer, 0, length) + path[existing.Length..];
            }
        }
        return path;
    }

    private static readonly Lazy<IReadOnlyCollection<string>> Profiles = new(() =>
    {
        // Where Windows keeps all profiles, and the own one: it may lie elsewhere, like a redirected AppData.
        using var list = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        return WithRealPlaces(
        [
            list?.GetValue("ProfilesDirectory") as string,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            WindowsRoots.Resolve(KnownRoot.LocalAppData),
            WindowsRoots.Resolve(KnownRoot.RoamingAppData),
        ]);
    });

    private static readonly Lazy<IReadOnlyCollection<string>> ProtectedFolders = new(() =>
    [
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        WindowsRoots.Resolve(KnownRoot.ProgramFiles),
        WindowsRoots.Resolve(KnownRoot.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    ]);

    private static List<string> WithRealPlaces(IEnumerable<string?> folders)
    {
        var result = new List<string>();
        foreach (var folder in folders.Where(f => !string.IsNullOrEmpty(f)))
        {
            result.Add(folder!);
            try
            {
                result.Add(PathGuard.RealFolder(folder!));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The name itself still counts.
            }
        }
        return result;
    }

    // Context7: /websites/learn_microsoft_en-us_windows_win32 - GetLongPathNameW: 0 = no such file, otherwise the length.
    [DllImport("kernel32.dll", EntryPoint = "GetLongPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetLongPathName(string path, [Out] char[] longPath, int size);
}
