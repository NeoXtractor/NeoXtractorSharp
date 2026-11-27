using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Formats;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Npk;

/// <summary>
/// Main class for handling NPK/EXPK files, ported from core/npk/npk_file.py.
/// </summary>
public sealed class NpkFile : IArchiveReader
{
    private readonly FileStream _stream;
    private readonly Lock _statefulDecodeGate = new();
    private byte[]?[] _nxfnFiles;
    private Arc4? _arcKey;
    private ExpkKeyGenerator? _keyGenerator;
    private bool _disposed;

    public NpkFileType FileType { get; private set; }

    public int FileCount { get; private set; }

    public uint Var1 { get; private set; }

    public uint EncryptMode { get; private set; }

    public uint HashMode { get; private set; }

    public uint IndexOffset { get; private set; }

    public int InfoSize { get; private set; }

    public NpkReadOptions Options { get; }

    private readonly List<IndexRecord> _indices = [];
    private readonly Dictionary<int, ArchiveEntry> _entries = [];

    private sealed class IndexRecord : ArchiveIndexRecord
    {
        public uint Crc { get; set; }
        public CompressionType ZipFlag { get; set; }
        public DecryptionType EncryptFlag { get; set; }

        protected override string Compression => ZipFlag.ToString();
        protected override string Encryption => EncryptFlag.ToString();
    }

    public ArchiveEntryInfo GetEntryInfo(int index) => _indices[index].GetInfo();

    public string FilePath { get; }

    public string ArchiveType => FileType.ToString();

    public NpkFile(string filePath, NpkReadOptions? options = null)
    {
        FilePath = filePath;
        Options = options ?? new NpkReadOptions();
        _nxfnFiles = [];

        Log.Info($"Opening NPK file: {filePath}");

        _stream = SharedFile.OpenRead(filePath);

        try
        {
            ReadHeader();
            ReadIndices();
        }
        catch
        {
            _stream.Dispose();
            throw;
        }
    }

    private void ReadHeader()
    {
        Log.Debug($"Reading NPK header from {FilePath}");

        Span<byte> magic = stackalloc byte[4];
        _stream.ReadExactly(magic);

        if (magic.SequenceEqual("NXPK"u8))
        {
            FileType = NpkFileType.Nxpk;
        }
        else if (magic.SequenceEqual("EXPK"u8))
        {
            FileType = NpkFileType.Expk;
        }
        else
        {
            throw new InvalidDataException($"Not a valid NPK file: {FilePath}");
        }

        Log.Debug($"NPK type: {FileType}");

        FileCount = (int)BinaryReaderEx.ReadUInt32(_stream);
        Var1 = BinaryReaderEx.ReadUInt32(_stream);
        EncryptMode = BinaryReaderEx.ReadUInt32(_stream);
        HashMode = BinaryReaderEx.ReadUInt32(_stream);
        IndexOffset = BinaryReaderEx.ReadUInt32(_stream);

        Log.Info($"NPK entry count: {FileCount}");
        Log.Info($"NPK unknown var: {Var1}");
        Log.Info($"NPK encryption mode: {EncryptMode}");
        Log.Info($"NPK hash mode: {HashMode}");
        Log.Info($"NPK index offset: 0x{IndexOffset:X}");

        InfoSize = Options.InfoSize ?? DetermineInfoSize();

        Log.Debug($"NPK index entry size: {InfoSize}");

        _nxfnFiles = null!;
        if (HashMode == 2)
        {
            _stream.Seek(IndexOffset + FileCount * InfoSize, SeekOrigin.Begin);
            _nxfnFiles = ReadNullSeparated(_stream);
        }
        else if (HashMode == 3)
        {
            _arcKey = new Arc4("61ea476e-8201-11e5-864b-fcaa147137b7");
        }
        else if (EncryptMode == 256)
        {
            _nxfnFiles = ReadNameTable(IndexOffset + FileCount * InfoSize);
        }
    }

    /// <summary>
    /// Reads the name table that follows the index. Older packages store a
    /// 16-byte block followed by null-separated UTF-8 names; 2026-era packages
    /// use an "NXFN" header (version + compressed/decompressed sizes) followed
    /// by a zlib stream of the same null-separated names.
    /// </summary>
    private byte[]?[] ReadNameTable(long offset)
    {
        _stream.Seek(offset, SeekOrigin.Begin);
        var header = new byte[16];
        var read = _stream.Read(header, 0, header.Length);
        if (read == header.Length && header.AsSpan(0, 4).SequenceEqual("NXFN"u8))
        {
            try
            {
                using var zlib = new ZLibStream(_stream, CompressionMode.Decompress, leaveOpen: true);
                using var raw = new MemoryStream();
                zlib.CopyTo(raw);
                return ReadNullSeparated(new MemoryStream(raw.ToArray()));
            }
            catch (InvalidDataException exception)
            {
                Log.Warning($"NXFN name table is not a valid zlib stream: {exception.Message}");
            }
        }

        _stream.Seek(offset + 16, SeekOrigin.Begin);
        return ReadNullSeparated(_stream);
    }

    private static byte[]?[] ReadNullSeparated(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var all = ms.ToArray();
        var parts = new List<byte[]>();
        var start = 0;
        for (var i = 0; i <= all.Length; i++)
        {
            if (i == all.Length || all[i] == 0)
            {
                if (i > start)
                {
                    parts.Add(all[start..i]);
                }
                start = i + 1;
            }
        }
        return parts.Cast<byte[]?>().ToArray();
    }

    private int DetermineInfoSize()
    {
        if (EncryptMode == 256 || HashMode == 2)
        {
            return 0x1C; // 28 bytes
        }
        if (Var1 == 1)
        {
            return 0x20;
        }

        var currentPos = _stream.Position;
        _stream.Seek(IndexOffset, SeekOrigin.Begin);
        var indexStart = _stream.Position;
        var indexEnd = _stream.Length;
        _stream.Seek(currentPos, SeekOrigin.Begin);

        // The total size of the index divided by number of files gives us the entry size.
        return (int)((indexEnd - indexStart) / FileCount);
    }

    private void ReadIndices()
    {
        _indices.Clear();

        _stream.Seek(IndexOffset, SeekOrigin.Begin);
        if (Var1 == 1)
        {
            _stream.Seek(-(long)InfoSize * FileCount, SeekOrigin.End);
        }

        var indexData = new byte[FileCount * InfoSize];
        _stream.ReadExactly(indexData);

        if (FileType == NpkFileType.Expk)
        {
            _keyGenerator = new ExpkKeyGenerator();
            indexData = _keyGenerator.Decrypt(indexData);
        }
        if (HashMode == 3 && _arcKey is not null)
        {
            indexData = _arcKey.Decrypt(indexData);
        }
        if (EncryptMode == 3)
        {
            indexData = EggParty.DecryptIndex(indexData);
        }

        using var buf = new MemoryStream(indexData);
        for (var i = 0; i < FileCount; i++)
        {
            var index = new IndexRecord();

            if (InfoSize == 28)
            {
                // 32-bit file signature
                index.FileSignature = BinaryReaderEx.ReadUInt32(buf);
            }
            else if (InfoSize == 32)
            {
                // 64-bit file signature (NeoX 2.0)
                index.FileSignature = BinaryReaderEx.ReadUInt64(buf);
            }

            index.FileOffset = BinaryReaderEx.ReadUInt32(buf);
            index.FileLength = BinaryReaderEx.ReadUInt32(buf);
            index.FileOriginalLength = BinaryReaderEx.ReadUInt32(buf);
            BinaryReaderEx.ReadUInt32(buf); // compressed CRC
            index.Crc = BinaryReaderEx.ReadUInt32(buf);

            var zipFlag = BinaryReaderEx.ReadUInt16(buf);
            if (zipFlag == 5)
            {
                // Still LZ4
                zipFlag = 2;
            }
            index.ZipFlag = new CompressionType(zipFlag);

            var encryptFlag = BinaryReaderEx.ReadUInt16(buf);
            if (encryptFlag == 3)
            {
                // Still Advanced XOR
                encryptFlag = 2;
            }
            index.EncryptFlag = new DecryptionType(encryptFlag);

            // Store file structure name if available
            var fileStructure = _nxfnFiles is not null && i < _nxfnFiles.Length ? _nxfnFiles[i] : null;

            Log.Debug($"Index {i}: {index.GetInfo()}");

            // Generate a filename
            if (fileStructure is not null)
            {
                try
                {
                    index.Filename = System.Text.Encoding.UTF8.GetString(fileStructure);
                }
                catch (DecoderFallbackException)
                {
                    index.Filename = $"0x{index.FileSignature:x}";
                }
            }
            else
            {
                index.Filename = $"0x{index.FileSignature:x}";
            }

            _indices.Add(index);
        }
    }

    public bool IsEntryLoaded(int index) => _entries.ContainsKey(index);

    public bool HasEntryData(int index) =>
        _entries.TryGetValue(index, out var entry) && !entry.DataReleased;

    public void ReleaseEntryData(int index)
    {
        if (_entries.TryGetValue(index, out var entry))
        {
            entry.ReleaseData();
        }
    }

    public ArchiveEntry? FindEntryByName(string path)
    {
        path = path.Replace("/", "\\").Split('.', 2)[0];
        for (var ind = 0; ind < _entries.Count; ind++)
        {
            if (_entries.TryGetValue(ind, out var entry) && entry.Basename.Contains(path))
            {
                return entry;
            }
        }
        return null;
    }

    public ArchiveEntry? FindEntryById(int index)
    {
        if (index >= 0 && index < _indices.Count && _entries.TryGetValue(index, out var entry))
        {
            return entry;
        }

        if (index < 0 || index >= _indices.Count)
        {
            var failed = new ArchiveEntry();
            Log.Critical($"Entry index out of range: {index}");
            failed.DataFlags |= ArchiveEntryDataFlags.Error;
            return failed;
        }

        return null;
    }

    /// <summary>
    /// Hash mode 3 decrypts payloads with a single ARC4 keystream that advances
    /// per entry, so those archives must be decoded in index order.
    /// </summary>
    public bool CanDecodeConcurrently => HashMode != 3;

    /// <summary>
    /// Loads an entry into the entry cache using the archive's own stream.
    /// </summary>
    public ArchiveEntry LoadEntry(int index)
    {
        var entry = DecodeEntry(index);
        PublishEntry(index, entry);
        return entry;
    }

    /// <summary>
    /// Loads an entry into the entry cache (load_entry).
    /// </summary>
    public ArchiveEntry LoadEntry(int index, Stream stream)
    {
        var entry = DecodeEntry(index, (offset, buffer) =>
        {
            stream.Seek(offset, SeekOrigin.Begin);
            stream.ReadExactly(buffer);
        });
        PublishEntry(index, entry);
        return entry;
    }

    /// <summary>
    /// Decodes an entry from the archive stream without caching it.
    /// </summary>
    public ArchiveEntry DecodeEntry(int index) => DecodeEntry(index, ReadPayloadAt);

    /// <summary>Publishes a decoded entry into the entry cache.</summary>
    public void PublishEntry(int index, ArchiveEntry entry) => _entries[index] = entry;

    private ArchiveEntry DecodeEntry(int index, Action<long, byte[]> readPayload)
    {
        if (CanDecodeConcurrently)
        {
            return DecodeEntryCore(index, readPayload);
        }

        lock (_statefulDecodeGate)
        {
            return DecodeEntryCore(index, readPayload);
        }
    }

    private ArchiveEntry DecodeEntryCore(int index, Action<long, byte[]> readPayload)
    {
        var record = _indices[index];
        var entry = new ArchiveEntry(record);
        LoadEntryData(entry, record, readPayload);

        // Update filename with extension.
        // For NXFN-backed names, keep an existing extension, otherwise append the detected one.
        var existingExt = Path.GetExtension(entry.Filename);
        if (existingExt.Length == 0 && !string.IsNullOrEmpty(entry.Extension))
        {
            entry.Filename = $"{entry.Filename}.{entry.Extension}";
        }

        entry.State = ArchiveEntryState.Cached;
        return entry;
    }

    private void ReadPayloadAt(long offset, byte[] buffer)
    {
        var handle = _stream.SafeFileHandle;
        var total = 0;
        while (total < buffer.Length)
        {
            var read = RandomAccess.Read(handle, buffer.AsSpan(total), offset + total);
            if (read <= 0)
            {
                throw new EndOfStreamException(
                    $"{FilePath}: unexpected end of data at 0x{offset + total:X} while reading an entry");
            }

            total += read;
        }
    }

    private static byte[] DecompressEntry(byte[] data, CompressionType compression, uint originalLength) =>
        compression.Value switch
        {
            CompressionType.Zlib => Decompression.ZlibDecompress(data, originalLength),
            CompressionType.Lz4 => Decompression.Lz4Decompress(data, originalLength),
            CompressionType.Zstandard => Decompression.ZstdDecompress(data),
            _ => data,
        };

    private void LoadEntryData(ArchiveEntry entry, IndexRecord record, Action<long, byte[]> readPayload)
    {
        entry.Data = new byte[entry.FileLength];
        readPayload(entry.FileOffset, entry.Data);

        if (FileType == NpkFileType.Expk && _keyGenerator is not null)
        {
            entry.Data = _keyGenerator.Decrypt(entry.Data);
        }

        if (record.EncryptFlag.Value != DecryptionType.None)
        {
            var key = Options.DecryptionKey;
            if (record.EncryptFlag.Value == DecryptionType.BasicXor && key is null)
            {
                entry.DataFlags |= ArchiveEntryDataFlags.Encrypted;
            }

            entry.Data = Decryption.DecryptEntry(entry.Data, record.EncryptFlag,
                record.FileLength, record.FileOriginalLength, record.Crc, key);
        }

        // entry.zip_flag == CompressionType.NONE and self.hash_mode == 3:
        // Special case: ARC4-LZ4 compression
        var triedAndFailed = HashMode != 3;

        if (HashMode == 3 && !triedAndFailed && _arcKey is not null)
        {
            try
            {
                if (record.ZipFlag.Value == CompressionType.None)
                {
                    entry.Data = _arcKey.Decrypt(entry.Data);
                }
                else if (record.ZipFlag.Value == CompressionType.Lz4)
                {
                    entry.Data = DecompressEntry(entry.Data, record.ZipFlag, record.FileOriginalLength);
                }
            }
            catch
            {
                triedAndFailed = true;
            }
        }

        if (record.ZipFlag.Value != CompressionType.None && triedAndFailed)
        {
            try
            {
                entry.Data = DecompressEntry(entry.Data, record.ZipFlag, record.FileOriginalLength);
            }
            catch
            {
                if (record.EncryptFlag.Value == DecryptionType.BasicXor)
                {
                    Log.Error("Error decompressing the file, did you choose the correct key for this NPK?");
                    entry.DataFlags |= ArchiveEntryDataFlags.Encrypted;
                }
                else
                {
                    Log.Critical($"Error decompressing the file using {record.ZipFlag} compression, open a GitHub issue");
                    entry.DataFlags |= ArchiveEntryDataFlags.Error;
                }
                return;
            }
        }

        // Continuously strip simple wrappers and unpack nested payloads.
        entry.UnwrapLayers.Clear();
        var seenSignatures = new HashSet<(int, byte[])>(new ByteArrayKeyComparer());
        const int maxLayers = 32;
        for (var layer = 0; layer < maxLayers; layer++)
        {
            var headLen = Math.Min(16, entry.Data.Length);
            var signature = (entry.Data.Length, entry.Data[0..headLen]);
            if (!seenSignatures.Add(signature))
            {
                break;
            }

            var stripped = Decompression.StripNoneWrapper(entry.Data);
            if (!stripped.AsSpan().SequenceEqual(entry.Data))
            {
                entry.Data = stripped;
                entry.UnwrapLayers.Add("NONE");
                continue;
            }

            if (Decompression.CheckLz4Like(entry.Data))
            {
                byte[] unpacked;
                try
                {
                    unpacked = Decompression.UnpackLz4Like(entry.Data);
                }
                catch
                {
                    break;
                }
                if (unpacked.Length > 0 && !unpacked.AsSpan().SequenceEqual(entry.Data))
                {
                    entry.Data = unpacked;
                    entry.UnwrapLayers.Add("LZ4_LIKE");
                    continue;
                }
            }

            if (Decompression.CheckRotor(entry.Data))
            {
                byte[] unpacked;
                try
                {
                    unpacked = Decompression.UnpackRotor(entry.Data);
                }
                catch (Exception exc)
                {
                    // The 2-byte marker can collide with ordinary payloads;
                    // keep the original bytes rather than dropping the entry.
                    Decompression.LogRotorFailure(entry.Filename, exc);
                    break;
                }

                entry.DataFlags |= ArchiveEntryDataFlags.RotorPacked;
                entry.Data = unpacked;
                entry.UnwrapLayers.Add("ROTOR");
                continue;
            }

            if (Decompression.CheckNxs3(entry.Data))
            {
                entry.DataFlags |= ArchiveEntryDataFlags.Nxs3Packed;
                entry.Data = Decompression.UnpackNxs3(entry.Data);
                entry.UnwrapLayers.Add("NXS3");
                continue;
            }

            break;
        }

        var binary = Detection.IsBinary(entry.Data);
        if (!binary)
        {
            entry.DataFlags |= ArchiveEntryDataFlags.Text;
        }

        var processed = FormatRegistry.ProcessEntryWithProcessors(entry);
        if (processed && !Detection.IsBinary(entry.Data))
        {
            entry.DataFlags |= ArchiveEntryDataFlags.Text;
        }

        entry.Extension = Detection.GetExt(entry.Data, entry.DataFlags);
        var category = Detection.GetFileCategory(entry.Extension);

        Log.Debug($"Entry {entry.Filename}: {category}");
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _stream.Dispose();
            _disposed = true;
        }
    }

    private sealed class ByteArrayKeyComparer : IEqualityComparer<(int, byte[])>
    {
        public bool Equals((int, byte[]) x, (int, byte[]) y) =>
            x.Item1 == y.Item1 && x.Item2.AsSpan().SequenceEqual(y.Item2.AsSpan());

        public int GetHashCode((int, byte[]) obj)
        {
            var hash = new HashCode();
            hash.Add(obj.Item1);
            foreach (var b in obj.Item2)
            {
                hash.Add(b);
            }
            return hash.ToHashCode();
        }
    }
}
