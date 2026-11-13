using System.Buffers.Binary;

namespace NeoXtractor.Core.Wpk;

/// <summary>The resolved payload plus how it was found (core/wpk/payload_window.py).</summary>
public sealed record PayloadWindow(byte[] Payload, int HdrSize, string Source);

/// <summary>
/// Locate where an IDX entry's payload really starts inside its resource.
/// The window is resolved from the bytes, never from the record size.
/// </summary>
public static class WpkPayloadWindow
{
    public const int MaxWrapperHeader = 0x100;
    public const int EmbeddedSizeOff = 0x20;
    public const int EmbeddedHdrOff = 0x24;

    private static readonly byte[][] Stage1Tags = ["PC"u8.ToArray(), "AC"u8.ToArray(), "XC"u8.ToArray()];

    private static bool IsStage1Tag(ReadOnlySpan<byte> head)
    {
        if (head.Length < 2)
        {
            return false;
        }
        foreach (var tag in Stage1Tags)
        {
            if (head[..2].SequenceEqual(tag))
            {
                return true;
            }
        }
        return false;
    }

    public static PayloadWindow Resolve(Func<long, int, byte[]> read, long fileOffset, long payloadSize, long hdrSize)
    {
        byte[] Take(long offset, long length) => length <= 0 ? [] : read(fileOffset + offset, (int)length);

        var head = Take(0, WpkConstants.MinEmbeddedHeaderSize);
        if (head.Length >= WpkConstants.MinEmbeddedHeaderSize
            && head.AsSpan(0, 4).SequenceEqual(WpkConstants.EmbeddedMagic))
        {
            var innerHdr = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(EmbeddedHdrOff, 2));
            var innerSize = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(EmbeddedSizeOff, 4));
            if (innerHdr is >= 8 and <= MaxWrapperHeader)
            {
                var size = innerSize != 0 ? innerSize : (uint)payloadSize;
                var body = Take(innerHdr, size);
                if (body.Length == size)
                {
                    return new PayloadWindow(body, innerHdr, "embedded");
                }
            }
        }

        var bare = Take(0, payloadSize);
        if (IsStage1Tag(bare))
        {
            return new PayloadWindow(bare, 0, "bare");
        }

        if (hdrSize != 0)
        {
            var shifted = Take(hdrSize, payloadSize);
            if (IsStage1Tag(shifted))
            {
                return new PayloadWindow(shifted, (int)hdrSize, "record_hdr");
            }
        }

        // Unknown layout: keep the raw window so detection/logging can report it.
        return new PayloadWindow(bare, 0, "fallback");
    }
}
