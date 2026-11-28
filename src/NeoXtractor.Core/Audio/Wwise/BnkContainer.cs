using System.Buffers.Binary;

namespace NeoXtractor.Core.Audio.Wwise;

/// <summary>Wwise sound bank (.bnk) reader shared by every game (core/wem/bnk.py).</summary>
public static class BnkContainer
{
    /// <summary>Return (shortID, wem bytes) for every inline media of a bank.</summary>
    public static List<(uint ShortId, byte[] Wem)> ExtractWemMedia(byte[] bankData)
    {
        var media = new List<(uint, byte[])>();
        if (bankData.Length < 8 || !bankData.AsSpan(0, 4).SequenceEqual("BKHD"u8))
        {
            return media;
        }

        (int Offset, int Size)? didx = null;
        (int Offset, int Size)? dataChunk = null;
        var offset = 0;
        while (offset <= bankData.Length - 8)
        {
            var tag = bankData.AsSpan(offset, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(bankData.AsSpan(offset + 4, 4));
            var payload = offset + 8;
            if (size > bankData.Length - payload)
            {
                throw new InvalidDataException("Truncated Wwise BNK chunk.");
            }
            if (tag.SequenceEqual("DIDX"u8) && size >= 12)
            {
                didx = (payload, (int)size);
            }
            else if (tag.SequenceEqual("DATA"u8))
            {
                dataChunk = (payload, (int)size);
            }
            offset = payload + (int)size;
        }

        if (didx is null || dataChunk is null)
        {
            return media;
        }

        var (dataStart, dataSize) = dataChunk.Value;
        for (var index = 0; index < didx.Value.Size / 12; index++)
        {
            var record = didx.Value.Offset + 12 * index;
            var shortId = BinaryPrimitives.ReadUInt32LittleEndian(bankData.AsSpan(record, 4));
            var relOffset = BinaryPrimitives.ReadUInt32LittleEndian(bankData.AsSpan(record + 4, 4));
            var length = BinaryPrimitives.ReadUInt32LittleEndian(bankData.AsSpan(record + 8, 4));
            if (length == 0 || (long)relOffset + length > dataSize)
            {
                continue;
            }
            var start = dataStart + (int)relOffset;
            media.Add((shortId, bankData[start..(start + (int)length)]));
        }
        return media;
    }

    /// <summary>Lists and extracts the embedded WEM payloads of a BNK file.</summary>
    public sealed class Bnk
    {
        public Bnk(byte[] data)
        {
            Files = ExtractWemMedia(data)
                .Select(entry => (entry.ShortId.ToString(), entry.Wem))
                .ToList();
        }

        public List<(string FileId, byte[] Content)> Files { get; }

        public List<string> ListFiles() => Files.Select(f => f.FileId).ToList();

        public byte[]? GetFileContent(string fileId)
        {
            foreach (var (embeddedId, content) in Files)
            {
                if (embeddedId == fileId)
                {
                    return content;
                }
            }
            return null;
        }
    }
}
