using System.Diagnostics;
using System.Text;

namespace PCMover.Windows;

public sealed record ProcessResult(int ExitCode, string Output);

/// <summary>
/// Runs a command-line tool without a window and collects its output. Only by full path: Windows would look for a bare
/// name in PCMover's folder and in the working directory first.
/// </summary>
public static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(string fileName, IEnumerable<string> arguments, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        if (!Path.IsPathFullyQualified(fileName))
        {
            throw new ArgumentException($"„{fileName}“ ist kein vollständiger Pfad", nameof(fileName));
        }
        var start = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{fileName} konnte nicht gestartet werden");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout ?? TimeSpan.FromMinutes(30));
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            // Kill does not wait; until the end the tool may still hold files the caller wants to remove.
            process.WaitForExit(TimeSpan.FromSeconds(5));
            throw;
        }
        return new ProcessResult(process.ExitCode, (await output.ConfigureAwait(false)) + (await error.ConfigureAwait(false)));
    }
}
