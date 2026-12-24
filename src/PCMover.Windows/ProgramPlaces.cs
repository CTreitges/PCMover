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
        /// <summary>Windows, Program Files, ProgramData: only an admin replaces the programs there.</summary>
        Protected,

        /// <summary>Any other folder. Below C:\ and on other drives new folders let every user change files.</summary>
        Open,

        UserProfile,

        /// <summary>A junction on the way does not say where it leads.</summary>
        Unknown,
    }

    /// <summary>Why a service or a task with a system account must not start from there; null if it may.</summary>
    internal static string? Refusal(Place place) => place switch
    {
        Place.UserProfile => "weil das Programm im Benutzerprofil liegt: Ohne Administratorrechte ließe es sich austauschen und liefe dann unter einem Systemkonto",
        Place.Unknown => "weil sich nicht feststellen lässt, in welchem Ordner das Programm wirklich liegt (Ordner-Verknüpfung)",
        _ => null,
    };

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
                    var drive = Path.GetPathRoot(path)!;
                    return PathGuard.FindFolderLink(drive, path[drive.Length..]) is null ? place : Place.Unknown;
                }
                if (next.Contains(@"\Volume{", StringComparison.OrdinalIgnoreCase))
                {
                    // A drive without a letter; .NET drops the \\?\ in front and would look in the current folder.
                    return Place.Unknown;
                }
                path = next;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Where it leads cannot be told, see below.
        }
        return Place.Unknown;
    }

    /// <summary>Variables filled in, no \\?\ in front, long names instead of PROGRA~1 (GetFullPath). A name without a folder is looked up in System32 first.</summary>
    private static string AsWindowsReadsIt(string file)
    {
        var path = Environment.ExpandEnvironmentVariables(file);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            path = path[4..];
        }
        return Path.GetFullPath(path, Environment.SystemDirectory);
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
}
