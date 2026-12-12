using System.IO;

namespace Clarify.Windows.Utilities;

/// <summary>Crash-safe file writes: the new content goes to a sibling temp file, is flushed to disk,
/// then replaces the target in one rename. A crash or power loss mid-write leaves either the old file
/// or the new one, never a truncated mix (which a plain <see cref="File.Create(string)"/> can).</summary>
public static class AtomicFile
{
    private const int MoveAttempts = 5;

    public static async Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = path + ".tmp";
        await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await stream.WriteAsync(bytes, cancellationToken);
            stream.Flush(flushToDisk: true);
        }

        // The rename can briefly fail while an antivirus or indexer has the target open: retry a little.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tempPath, path, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < MoveAttempts)
            {
                await Task.Delay(50 * attempt, cancellationToken);
            }
            catch (UnauthorizedAccessException) when (attempt < MoveAttempts)
            {
                await Task.Delay(50 * attempt, cancellationToken);
            }
        }
    }
}
