using System.Security.Cryptography;

namespace PCMover.Core.Packaging;

/// <summary>
/// Copies files in chunks, reports bytes as they go and computes SHA-256 on the way. Uses synchronous sequential
/// I/O: the callers already run on worker threads, and for local disks overlapped I/O on Windows is slower.
/// </summary>
public static class FileCopier
{
    private const int BufferSize = 1024 * 1024;

    public static Task<string> CopyAsync(string source, string destination, Action<long>? onBytes, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.SequentialScan))
        using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.SequentialScan))
        {
            if (input.Length > 0)
            {
                output.SetLength(input.Length);
            }
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
                output.Write(buffer, 0, read);
                onBytes?.Invoke(read);
            }
        }
        File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(source));
        return Task.FromResult(Convert.ToHexString(hash.GetHashAndReset()));
    }

    public static Task<string> HashAsync(string path, Action<long>? onBytes, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
            onBytes?.Invoke(read);
        }
        return Task.FromResult(Convert.ToHexString(hash.GetHashAndReset()));
    }
}
