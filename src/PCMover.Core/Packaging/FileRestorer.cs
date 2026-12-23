using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Safety;

namespace PCMover.Core.Packaging;

/// <summary>What the import does with a program that is already installed on the target PC.</summary>
public enum ConflictChoice
{
    /// <summary>Program not installed yet: import everything.</summary>
    Install,

    /// <summary>Leave the program alone.</summary>
    Skip,

    /// <summary>Keep the installed program, take over settings (AppData, registry) only.</summary>
    SettingsOnly,

    /// <summary>Replace program files and settings; everything overwritten goes to the backup first.</summary>
    Replace,
}

/// <summary>
/// Restores package files to the target PC. Never deletes anything; a file that would be overwritten is copied
/// to the backup folder first (threat T5). Files the package does not name stay untouched. Files in a place the
/// rules lock (<see cref="PackageRules.BlockedPlace"/>) are left out and logged as blocked.
/// </summary>
public static class FileRestorer
{
    public static bool IncludesProgramFiles(ConflictChoice choice) => choice is ConflictChoice.Install or ConflictChoice.Replace;

    public static bool Includes(ConflictChoice choice, FileKind kind) => choice switch
    {
        ConflictChoice.Skip => false,
        ConflictChoice.SettingsOnly => kind == FileKind.Settings,
        _ => true,
    };

    public static async Task<(int Restored, int BackedUp)> RestoreAsync(
        string packageDirectory,
        PackageManifest manifest,
        Func<KnownRoot, string> resolveRoot,
        ConflictChoice choice,
        string backupDirectory,
        JobContext context,
        OperationLog log,
        bool installedByWinget = false)
    {
        var token = context.CancellationToken;
        var restored = 0;
        var backedUp = 0;
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            // The rule is enforced here, at the write, whatever the caller checked before (threat T3).
            if (PackageRules.BlockedPlace(manifest, file, resolveRoot) is { } blockedReason)
            {
                log.Write(LogEvent.Blocked, $"{file.Root}\\{file.TargetPath}", blockedReason);
                context.Done(file.Size);
                continue;
            }
            // After a winget install the installer has laid down program files and shortcuts itself.
            var wingetDidIt = installedByWinget && file.Kind is FileKind.Program or FileKind.Shortcut;
            if (!Includes(choice, file.Kind) || wingetDidIt)
            {
                log.Write(LogEvent.Skipped, $"{file.Root}\\{file.TargetPath}", wingetDidIt ? "von winget installiert" : $"Auswahl {choice}");
                context.Done(file.Size);
                continue;
            }
            var source = PathGuard.Resolve(packageDirectory, file.PackagePath);
            var destination = PathGuard.Resolve(resolveRoot(file.Root), file.TargetPath);
            if (File.Exists(destination))
            {
                var backup = PathGuard.Resolve(backupDirectory, $"{file.Root}\\{file.TargetPath}");
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Copy(destination, backup, overwrite: true);
                backedUp++;
            }
            // Copy next to the target first and only replace it when the hash matches: a package changed after the
            // check (network share) or a cancel mid-copy never leaves a broken file in the program folder.
            var temp = destination + ".pcmover-tmp";
            try
            {
                var hash = await FileCopier.CopyAsync(source, temp, context.Done, token).ConfigureAwait(false);
                if (!hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new UnsafePackageException($"Prüfsumme falsch beim Kopieren: {file.PackagePath}");
                }
                File.Move(temp, destination, overwrite: true);
            }
            catch (Exception ex)
            {
                File.Delete(temp);
                log.Write(LogEvent.Failed, $"{file.Root}\\{file.TargetPath}", ex is OperationCanceledException ? "abgebrochen" : ex.Message);
                throw;
            }
            log.Write(LogEvent.Copied, $"{file.Root}\\{file.TargetPath}", bytes: file.Size);
            restored++;
        }
        return (restored, backedUp);
    }
}
