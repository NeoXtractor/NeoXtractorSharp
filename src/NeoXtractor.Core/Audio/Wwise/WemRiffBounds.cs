namespace NeoXtractor.Core.Audio.Wwise;

/// <summary>Checks RIFF section bounds before a WEM reader seeks or reads a chunk.</summary>
internal static class WemRiffBounds
{
    public static long ChunkEnd(int chunkOffset, uint chunkSize, long riffSize)
    {
        var end = chunkOffset + 8L + chunkSize;
        if (end > riffSize)
        {
            throw new ParseErrorStr("RIFF chunk truncated");
        }

        return end;
    }

    public static int NextChunk(int chunkOffset, uint chunkSize, long riffSize) =>
        (int)Math.Min(riffSize, ChunkEnd(chunkOffset, chunkSize, riffSize) + (chunkSize & 1));
}
