namespace NeoXtractor.Core.Infrastructure;

/// <summary>
/// Opens package files for reading with retries for short-lived sharing violations.
/// </summary>
/// <remarks>
/// Share only reads so that a Windows writer cannot invalidate offsets from a
/// cached index while the package handle is open.
/// </remarks>
public static class SharedFile
{
    private const int Attempts = 6;
    private const int SharingViolation = 32;
    private const int LockViolation = 33;

    /// <summary>Opens a read-only handle and retries transient sharing violations.</summary>
    public static FileStream OpenRead(string path, FileOptions options = FileOptions.None) =>
        OpenRead(path, retrySharingViolations: true, options: options);

    internal static FileStream OpenRead(string path, bool retrySharingViolations, FileOptions options = FileOptions.None)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 0x10000, options);
            }
            catch (IOException exception) when (retrySharingViolations && attempt < Attempts && IsTransient(exception))
            {
                Thread.Sleep(20 * attempt);
            }
        }
    }

    /// <summary>Reads a whole file with the same sharing rules as <see cref="OpenRead"/>.</summary>
    public static byte[] ReadAllBytes(string path)
    {
        using var stream = OpenRead(path, FileOptions.SequentialScan);
        var buffer = new byte[stream.Length];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private static bool IsTransient(IOException exception) =>
        (exception.HResult & 0xFFFF) is SharingViolation or LockViolation;
}
