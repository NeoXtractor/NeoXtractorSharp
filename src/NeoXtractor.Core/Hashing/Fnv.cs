using System.Text;

namespace NeoXtractor.Core.Hashing;

/// <summary>
/// FNV-1 32-bit hash used for Wwise event names
/// (id5mapping/wwise/hashes.py).
/// </summary>
public static class Fnv
{
    public const uint Mask32 = 0xFFFFFFFF;
    public const uint Offset = 2166136261;
    public const uint Prime = 16777619;

    /// <summary>FNV-1 32-bit hash of an event name (case-insensitive).</summary>
    public static uint Hash1(string name)
    {
        var lower = name.ToLowerInvariant();
        var value = Offset;
        foreach (var b in Encoding.UTF8.GetBytes(lower))
        {
            value = unchecked(value * Prime);
            value ^= b;
        }

        return value & Mask32;
    }
}
