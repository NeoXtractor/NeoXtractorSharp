namespace NeoXtractor.Plugin.EggyParty.Patch;

internal sealed record PatchEntry(
    ulong Signature,
    string Shard,
    long Offset,
    uint StoredSize,
    uint DecodedSize,
    byte Compression,
    byte Encryption,
    string Path);
