namespace NeoXtractor.Core.Infrastructure;

/// <summary>
/// Opens package files for reading without fighting other processes over the lock.
/// </summary>
/// <remarks>
/// Game clients, hot-update tools, antivirus scanners and sync clients hold package
/// files open for writing; a handle that only shares reads then fails with
/// "being used by another process". These helpers ask for read access while sharing
/// everything, and retry the short-lived locks that scanners take.
/// </remarks>
public static class SharedFile
{
    private const FileShare ShareAll = FileShare.ReadWrite | FileShare.Delete;
    private const int Attempts = 6;
    private const int SharingViolation = 32;
    private const int LockViolation = 33;

    /// <summary>Opens a file for reading, tolerating other writers and short-lived locks.</summary>
    public static FileStream OpenRead(string path, FileOptions options = FileOptions.None)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, ShareAll, 0x10000, options);
            }
            catch (IOException exception) when (attempt < Attempts && IsTransient(exception))
            {
                Thread.Sleep(20 * attempt);
            }
        }
    }

    /// <summary>Reads a whole file with the same sharing rules as <see cref="OpenRead"/>.</summary>
    public static byte[] ReadAllBytes(string path)
    {
        using var stream = OpenRead(path, FileOptions.SequentialScan);
        var length = stream.Length;
        var buffer = new byte[length];
        var read = 0;
        while (read < buffer.Length)
        {
            var count = stream.Read(buffer, read, buffer.Length - read);
            if (count <= 0)
            {
                break;
            }

            read += count;
        }

        return read == buffer.Length ? buffer : buffer[..read];
    }

    private static bool IsTransient(IOException exception) =>
        (exception.HResult & 0xFFFF) is SharingViolation or LockViolation;
}
