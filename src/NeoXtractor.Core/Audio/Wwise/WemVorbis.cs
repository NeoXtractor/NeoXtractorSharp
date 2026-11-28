namespace NeoXtractor.Core.Audio.Wwise;

/// <summary>
/// Wwise Vorbis WEM -> Ogg Vorbis. Port of WwiseRiffVorbis.cs: Wwise stores
/// standard Vorbis audio packets with a rewritten (stripped) setup header and,
/// depending on the build, rearranged packet fields. This rebuilds the setup
/// header (inline or from the packed codebook database), restores the packet
/// headers and writes a standard Ogg Vorbis stream.
/// </summary>
public sealed class WwiseRiffVorbis
{
    public const string? ForceNone = null;
    public const string ForceModPackets = "mod";
    public const string ForceNoModPackets = "no_mod";

    private readonly WemByteStream _stream;
    private bool _littleEndian = true;

    private long _riffSize = -1;
    private int _fmtOffset = -1;
    private int _cueOffset = -1;
    private int _listOffset = -1;
    private int _smplOffset = -1;
    private int _vorbOffset = -1;
    private int _dataOffset = -1;
    private long _fmtSize = -1;
    private long _cueSize = -1;
    private long _listSize = -1;
    private long _smplSize = -1;
    private long _vorbSize = -1;
    private long _dataSize = -1;

    private uint _extUnk;
    private uint _subtype;
    private uint _cueCount;
    private uint _loopCount;
    private uint _loopStart;
    private uint _loopEnd;

    private uint _setupPacketOffset;
    private uint _firstAudioPacketOffset;
    private uint _uid;
    private int _blocksize0Pow;
    private int _blocksize1Pow;

    private readonly int _fileSize;

    public bool InlineCodebooks { get; set; }
    public bool FullSetup { get; set; }
    public bool HeaderTriadPresent { get; private set; }
    public bool OldPacketHeaders { get; private set; }
    public bool NoGranule { get; private set; }
    public bool ModPackets { get; private set; }
    public int Channels { get; private set; }
    public int SampleRate { get; private set; }
    public uint AvgBytesPerSecond { get; private set; }
    public uint SampleCount { get; private set; }
    public string? CodebookFile { get; set; }

    public WwiseRiffVorbis(
        byte[] inputData,
        string? codebookFile = null,
        bool inlineCodebooks = false,
        bool fullSetup = false,
        string? forcePacketFormat = null,
        WemCodebookLibrary? sharedCodebooks = null)
    {
        SharedCodebooks = sharedCodebooks;
        CodebookFile = codebookFile;
        InlineCodebooks = inlineCodebooks;
        FullSetup = fullSetup;

        _stream = new WemByteStream(inputData);
        _fileSize = inputData.Length;

        ParseHeader();

        if (forcePacketFormat == ForceNoModPackets)
        {
            ModPackets = false;
        }
        else if (forcePacketFormat == ForceModPackets)
        {
            ModPackets = true;
        }

        // check/set loops now that we know total sample count
        if (_loopCount != 0)
        {
            if (_loopEnd == 0)
            {
                _loopEnd = SampleCount;
            }
            else
            {
                _loopEnd += 1;
            }
            if (_loopStart >= SampleCount || _loopEnd > SampleCount || _loopStart > _loopEnd)
            {
                throw new ParseErrorStr("loops out of range");
            }
        }
    }

    public WemCodebookLibrary? SharedCodebooks { get; }

    private ushort Read16() => _stream.Read16(_littleEndian);

    private uint Read32() => _stream.Read32(_littleEndian);

    private void ParseHeader()
    {
        var s = _stream;
        s.Seek(0);
        var riffHead = s.ReadFourcc();
        if (WemFourCc.Equals(riffHead, "RIFX"))
        {
            _littleEndian = false;
        }
        else if (WemFourCc.Equals(riffHead, "RIFF"))
        {
            _littleEndian = true;
        }
        else
        {
            throw new ParseErrorStr("missing RIFF");
        }

        _riffSize = (long)Read32() + 8;
        if (_riffSize > _fileSize)
        {
            throw new ParseErrorStr("RIFF truncated");
        }

        var waveHead = s.ReadFourcc();
        if (!WemFourCc.Equals(waveHead, "WAVE"))
        {
            throw new ParseErrorStr("missing WAVE");
        }

        var chunkOffset = 12;
        while (chunkOffset < _riffSize)
        {
            s.Seek(chunkOffset);
            if (chunkOffset + 8 > _riffSize)
            {
                throw new ParseErrorStr("chunk header truncated");
            }

            var chunkType = s.ReadFourcc();
            var chunkSize = Read32();

            switch (chunkType)
            {
                case var _ when WemFourCc.Equals(chunkType, "fmt "):
                    _fmtOffset = chunkOffset + 8;
                    _fmtSize = chunkSize;
                    break;
                case var _ when WemFourCc.Equals(chunkType, "cue "):
                    _cueOffset = chunkOffset + 8;
                    _cueSize = chunkSize;
                    break;
                case var _ when WemFourCc.Equals(chunkType, "LIST"):
                    _listOffset = chunkOffset + 8;
                    _listSize = chunkSize;
                    break;
                case var _ when WemFourCc.Equals(chunkType, "smpl"):
                    _smplOffset = chunkOffset + 8;
                    _smplSize = chunkSize;
                    break;
                case var _ when WemFourCc.Equals(chunkType, "vorb"):
                    _vorbOffset = chunkOffset + 8;
                    _vorbSize = chunkSize;
                    break;
                case var _ when WemFourCc.Equals(chunkType, "data"):
                    _dataOffset = chunkOffset + 8;
                    _dataSize = chunkSize;
                    break;
            }

            chunkOffset = (int)WemRiffBounds.ChunkEnd(chunkOffset, chunkSize, _riffSize);
        }

        if (chunkOffset > _riffSize)
        {
            throw new ParseErrorStr("chunk truncated");
        }

        if (_fmtOffset == -1 || _dataOffset == -1)
        {
            throw new ParseErrorStr("expected fmt, data chunks");
        }

        // read fmt
        if (_vorbOffset == -1 && _fmtSize != 0x42)
        {
            throw new ParseErrorStr("expected 0x42 fmt if vorb missing");
        }

        if (_vorbOffset != -1 && _fmtSize is not (0x28 or 0x18 or 0x12))
        {
            throw new ParseErrorStr("bad fmt size");
        }

        if (_vorbOffset == -1 && _fmtSize == 0x42)
        {
            // fake it out
            _vorbOffset = _fmtOffset + 0x18;
        }

        s.Seek(_fmtOffset);
        if (Read16() != 0xFFFF)
        {
            throw new ParseErrorStr("bad codec id");
        }
        Channels = Read16();
        SampleRate = (int)Read32();
        AvgBytesPerSecond = Read32();
        if (Read16() != 0)
        {
            throw new ParseErrorStr("bad block align");
        }
        if (Read16() != 0)
        {
            throw new ParseErrorStr("expected 0 bps");
        }
        if ((int)_fmtSize - 0x12 != Read16())
        {
            throw new ParseErrorStr("bad extra fmt length");
        }

        if (_fmtSize - 0x12 >= 2)
        {
            _extUnk = Read16();
            if (_fmtSize - 0x12 >= 6)
            {
                _subtype = Read32();
            }
        }

        if (_fmtSize == 0x28)
        {
            var whoknowsbuf = s.ReadExactly(16);
            byte[] whoknowsbufCheck = [1, 0, 0, 0, 0, 0, 0x10, 0, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71];
            if (!whoknowsbuf.AsSpan().SequenceEqual(whoknowsbufCheck))
            {
                throw new ParseErrorStr("expected signature in extra fmt?");
            }
        }

        // read cue
        if (_cueOffset != -1)
        {
            s.Seek(_cueOffset);
            _cueCount = Read32();
        }

        // read smpl
        if (_smplOffset != -1)
        {
            s.Seek(_smplOffset + 0x1C);
            _loopCount = Read32();

            if (_loopCount != 1)
            {
                throw new ParseErrorStr("expected one loop");
            }

            s.Seek(_smplOffset + 0x2C);
            _loopStart = Read32();
            _loopEnd = Read32();
        }

        // read vorb
        if (_vorbSize is not (-1 or 0x28 or 0x2A or 0x32 or 0x34))
        {
            throw new ParseErrorStr("bad vorb size");
        }

        s.Seek(_vorbOffset);
        SampleCount = Read32();

        if (_vorbSize is -1 or 0x2A)
        {
            NoGranule = true;

            s.Seek(_vorbOffset + 0x4);
            var modSignal = Read32();

            // seems to be 0xD9 when _mod_packets should be set
            // also seen 0xCB, 0xBC, 0xB2
            if (modSignal is not (0x4A or 0x4B or 0x69 or 0x70))
            {
                ModPackets = true;
            }
            s.Seek(_vorbOffset + 0x10);
        }
        else
        {
            s.Seek(_vorbOffset + 0x18);
        }

        _setupPacketOffset = Read32();
        _firstAudioPacketOffset = Read32();

        if (_vorbSize is -1 or 0x2A)
        {
            s.Seek(_vorbOffset + 0x24);
        }
        else if (_vorbSize is 0x32 or 0x34)
        {
            s.Seek(_vorbOffset + 0x2C);
        }

        if (_vorbSize is 0x28 or 0x2C)
        {
            // ok to leave uid / blocksizes unset
            HeaderTriadPresent = true;
            OldPacketHeaders = true;
        }
        else
        {
            _uid = Read32();
            var b0 = s.ReadByte();
            var b1 = s.ReadByte();
            if (b0 < 0 || b1 < 0)
            {
                throw new ParseErrorStr("file truncated");
            }
            _blocksize0Pow = b0;
            _blocksize1Pow = b1;
        }
    }

    private (int HeaderSize, uint Size, uint Granule, int PayloadOffset, int NextOffset) ReadPacket(
        int offset, bool noGranule)
    {
        _stream.Seek(offset);
        var size = Read16();
        uint granule = 0;
        var headerSize = noGranule ? 2 : 6;
        if (!noGranule)
        {
            granule = Read32();
        }
        return (headerSize, size, granule, offset + headerSize, offset + headerSize + size);
    }

    private (int HeaderSize, uint Size, uint Granule, int PayloadOffset, int NextOffset) ReadPacket8(int offset)
    {
        _stream.Seek(offset);
        var size = Read32();
        var granule = Read32();
        return (8, size, granule, offset + 8, offset + 8 + (int)size);
    }

    private static void WriteVorbisPacketHeader(WemBitWriter os, uint packetType)
    {
        os.Write(packetType, 8);
        foreach (var ch in "vorbis"u8)
        {
            os.Write(ch, 8);
        }
    }

    /// <summary>Port of WwiseRiffVorbis.GenerateOgg(Stream).</summary>
    public byte[] GenerateOgg()
    {
        var output = new MemoryStream();
        var os = new WemBitWriter(output);

        bool[]? modeBlockflag = null;
        var modeBits = 0;
        var prevBlockflag = false;

        if (HeaderTriadPresent)
        {
            GenerateOggHeaderWithTriad(os);
        }
        else
        {
            (modeBlockflag, modeBits) = GenerateOggHeader(os);
        }

        // Audio pages
        var offset = _dataOffset + (int)_firstAudioPacketOffset;
        var endOffset = _dataOffset + (int)_dataSize;

        uint computedGranule = 0;
        uint prevBlocksize = 0;

        while (offset < endOffset)
        {
            (int headerSize, uint size, uint granule, int payloadOffset, int nextOffset) tuple;
            if (OldPacketHeaders)
            {
                tuple = ReadPacket8(offset);
            }
            else
            {
                tuple = ReadPacket(offset, NoGranule);
            }
            var (headerSize, size, granule, payloadOffset, nextOffset) = tuple;

            if (offset + headerSize > endOffset)
            {
                throw new ParseErrorStr("page header truncated");
            }

            offset = payloadOffset;
            _stream.Seek(offset);

            // HACK: don't know what to do here
            if (granule == 0xFFFFFFFF)
            {
                os.SetGranule(1);
            }
            else
            {
                os.SetGranule(granule);
            }

            uint curBlocksize = 0;

            if (ModPackets)
            {
                // need to rebuild packet type and window info
                if (modeBlockflag is null)
                {
                    throw new ParseErrorStr("didn't load mode_blockflag");
                }

                // OUT: 1 bit packet type (0 == audio)
                os.Write(0, 1);

                var ss = new WemBitReader(_stream);
                // IN/OUT: N bit mode number (max 6 bits)
                var modeNumber = ss.Read(modeBits);
                os.Write(modeNumber, modeBits);

                // IN: remaining bits of first (input) byte
                var remainder = ss.Read(8 - modeBits);

                if (modeBlockflag[modeNumber])
                {
                    // long window, peek at next frame
                    _stream.Seek(nextOffset);
                    var nextBlockflag = false;
                    if (nextOffset + headerSize <= endOffset)
                    {
                        // mod_packets always goes with 6-byte headers
                        var (_, nextPacketSize, _, nextPayloadOffset, _) =
                            ReadPacket(nextOffset, NoGranule);
                        if (nextPacketSize > 0)
                        {
                            _stream.Seek(nextPayloadOffset);
                            var nss = new WemBitReader(_stream);
                            var nextModeNumber = nss.Read(modeBits);
                            nextBlockflag = modeBlockflag[nextModeNumber];
                        }
                    }

                    // OUT: previous window type bit
                    os.Write(prevBlockflag ? 1u : 0, 1);
                    // OUT: next window type bit
                    os.Write(nextBlockflag ? 1u : 0, 1);

                    // fix seek for rest of stream
                    _stream.Seek(offset + 1);
                }

                prevBlockflag = modeBlockflag[modeNumber];
                curBlocksize = 1u << (modeBlockflag[modeNumber] ? _blocksize1Pow : _blocksize0Pow);

                // OUT: remaining bits of first (input) byte
                os.Write(remainder, 8 - modeBits);
            }
            else
            {
                // nothing unusual for first byte
                var v = _stream.ReadByte();
                if (v < 0)
                {
                    throw new ParseErrorStr("file truncated");
                }

                // for granule position computation on "no granule" streams
                if (modeBlockflag is not null && modeBits > 0)
                {
                    var modeNumber = (int)((v >> 1) & ((1 << modeBits) - 1));
                    curBlocksize = 1u << (modeBlockflag[modeNumber] ? _blocksize1Pow : _blocksize0Pow);
                }

                os.Write((uint)v, 8);
            }

            // remainder of packet
            if (size > 1)
            {
                os.WriteBytes(_stream.ReadExactly((int)size - 1));
            }

            offset = nextOffset;

            if (NoGranule && !OldPacketHeaders && curBlocksize > 0)
            {
                // running granule before this block was added
                var prevGranule = computedGranule;

                if (prevBlocksize == 0)
                {
                    computedGranule += curBlocksize / 4;
                }
                else
                {
                    computedGranule += (prevBlocksize + curBlocksize) / 4;
                }
                prevBlocksize = curBlocksize;

                // Refine the final position with the RIFF sample count, but
                // only when it stays non-regressing and does not run past the
                // last block's end.
                if (offset == endOffset && SampleCount != 0)
                {
                    var reported = SampleCount;
                    if (prevGranule <= reported && reported <= computedGranule)
                    {
                        computedGranule = reported;
                    }
                }

                os.SetGranule(computedGranule);
            }

            os.FlushPage(last: offset == endOffset);
        }

        if (offset > endOffset)
        {
            throw new ParseErrorStr("page truncated");
        }

        os.Finish();
        return output.ToArray();
    }

    private (bool[] ModeBlockflag, int ModeBits) GenerateOggHeader(WemBitWriter os)
    {
        // generate identification packet
        WriteVorbisPacketHeader(os, 1);
        os.Write(0, 32); // version
        os.Write((uint)Channels, 8);
        os.Write((uint)SampleRate, 32);
        os.Write(0, 32); // bitrate_max
        os.Write(AvgBytesPerSecond * 8, 32); // bitrate_nominal
        os.Write(0, 32); // bitrate_minimum
        os.Write((uint)_blocksize0Pow, 4);
        os.Write((uint)_blocksize1Pow, 4);
        os.Write(1, 1); // framing

        // identification packet on its own page
        os.FlushPage();

        // generate comment packet
        WriteVorbisPacketHeader(os, 3);

        // empty vendor string
        os.Write(0, 32);

        if (_loopCount == 0)
        {
            os.Write(0, 32);
        }
        else
        {
            os.Write(2, 32);

            var loopStart = System.Text.Encoding.ASCII.GetBytes($"LoopStart={_loopStart}");
            os.Write((uint)loopStart.Length, 32);
            foreach (var ch in loopStart)
            {
                os.Write(ch, 8);
            }

            var loopEnd = System.Text.Encoding.ASCII.GetBytes($"LoopEnd={_loopEnd}");
            os.Write((uint)loopEnd.Length, 32);
            foreach (var ch in loopEnd)
            {
                os.Write(ch, 8);
            }
        }

        os.Write(1, 1); // framing
        os.FlushPage();

        // generate setup packet
        WriteVorbisPacketHeader(os, 5);

        var (headerSize, setupSize, setupGranule, payloadOffset, nextOffset) =
            ReadPacket(_dataOffset + (int)_setupPacketOffset, NoGranule);

        _stream.Seek(payloadOffset);
        if (setupGranule != 0)
        {
            throw new ParseErrorStr("setup packet granule != 0");
        }
        var ss = new WemBitReader(_stream);

        // codebook count
        var codebookCountLess1 = ss.Read(8);
        var codebookCount = codebookCountLess1 + 1;
        os.Write(codebookCountLess1, 8);

        // rebuild codebooks
        if (InlineCodebooks)
        {
            var cbl = new WemCodebookLibrary();

            for (uint i = 0; i < codebookCount; i++)
            {
                if (FullSetup)
                {
                    cbl.Copy(ss, os);
                }
                else
                {
                    cbl.RebuildStream(ss, 0, os);
                }
            }
        }
        else
        {
            // external codebooks
            var cbl = SharedCodebooks ?? new WemCodebookLibrary(CodebookFile);

            for (uint i = 0; i < codebookCount; i++)
            {
                var codebookId = ss.Read(10);
                try
                {
                    cbl.Rebuild((int)codebookId, os);
                }
                catch (InvalidId)
                {
                    if (codebookId == 0x342)
                    {
                        var codebookIdentifier = ss.Read(14);
                        if (codebookIdentifier == 0x1590)
                        {
                            // starts with BCV, probably --full-setup
                            throw new ParseErrorStr("invalid codebook id 0x342, try --full-setup");
                        }
                    }
                    throw;
                }
            }
        }

        // Time Domain transforms (placeholder)
        os.Write(0, 6); // time_count_less1
        os.Write(0, 16); // dummy time value

        bool[] modeBlockflag;
        int modeBits;

        if (FullSetup)
        {
            while (ss.TotalBitsRead < (long)setupSize * 8)
            {
                var bit = ss.Read(1);
                os.Write(bit, 1);
            }
            modeBlockflag = [];
            modeBits = 0;
        }
        else
        {
            // floor count
            var floorCountLess1 = ss.Read(6);
            var floorCount = floorCountLess1 + 1;
            os.Write(floorCountLess1, 6);

            // rebuild floors
            for (uint f = 0; f < floorCount; f++)
            {
                // Always floor type 1
                os.Write(1, 16);

                var floor1Partitions = ss.Read(5);
                os.Write(floor1Partitions, 5);

                var floor1PartitionClassList = new uint[floor1Partitions];

                uint maximumClass = 0;
                for (var j = 0; j < floor1Partitions; j++)
                {
                    var floor1PartitionClass = ss.Read(4);
                    os.Write(floor1PartitionClass, 4);

                    floor1PartitionClassList[j] = floor1PartitionClass;

                    if (floor1PartitionClass > maximumClass)
                    {
                        maximumClass = floor1PartitionClass;
                    }
                }

                var floor1ClassDimensionsList = new uint[maximumClass + 1];

                for (var j = 0; j < maximumClass + 1; j++)
                {
                    var classDimensionsLess1 = ss.Read(3);
                    os.Write(classDimensionsLess1, 3);

                    floor1ClassDimensionsList[j] = classDimensionsLess1 + 1;

                    var classSubclasses = ss.Read(2);
                    os.Write(classSubclasses, 2);

                    if (classSubclasses != 0)
                    {
                        var masterbook = ss.Read(8);
                        os.Write(masterbook, 8);

                        if (masterbook >= codebookCount)
                        {
                            throw new ParseErrorStr("invalid floor1 masterbook");
                        }
                    }

                    for (var k = 0; k < 1 << (int)classSubclasses; k++)
                    {
                        var subclassBookPlus1 = ss.Read(8);
                        os.Write(subclassBookPlus1, 8);

                        var subclassBook = (int)subclassBookPlus1 - 1;
                        if (subclassBook >= 0 && subclassBook >= codebookCount)
                        {
                            throw new ParseErrorStr("invalid floor1 subclass book");
                        }
                    }
                }

                var floor1MultiplierLess1 = ss.Read(2);
                os.Write(floor1MultiplierLess1, 2);

                var rangebits = ss.Read(4);
                os.Write(rangebits, 4);

                for (var j = 0; j < floor1Partitions; j++)
                {
                    var currentClassNumber = floor1PartitionClassList[j];
                    for (var k = 0; k < floor1ClassDimensionsList[currentClassNumber]; k++)
                    {
                        var x = ss.Read((int)rangebits);
                        os.Write(x, (int)rangebits);
                    }
                }
            }

            // residue count
            var residueCountLess1 = ss.Read(6);
            var residueCount = residueCountLess1 + 1;
            os.Write(residueCountLess1, 6);

            // rebuild residues
            for (uint r = 0; r < residueCount; r++)
            {
                var residueType = ss.Read(2);
                os.Write(residueType, 16);

                if (residueType > 2)
                {
                    throw new ParseErrorStr("invalid residue type");
                }

                var residueBegin = ss.Read(24);
                var residueEnd = ss.Read(24);
                var residuePartitionSizeLess1 = ss.Read(24);
                var residueClassificationsLess1 = ss.Read(6);
                var residueClassbook = ss.Read(8);
                var residueClassifications = residueClassificationsLess1 + 1;
                os.Write(residueBegin, 24);
                os.Write(residueEnd, 24);
                os.Write(residuePartitionSizeLess1, 24);
                os.Write(residueClassificationsLess1, 6);
                os.Write(residueClassbook, 8);

                if (residueClassbook >= codebookCount)
                {
                    throw new ParseErrorStr("invalid residue classbook");
                }

                var residueCascade = new uint[residueClassifications];

                for (var j = 0; j < residueClassifications; j++)
                {
                    uint highBits = 0;
                    var lowBits = ss.Read(3);
                    os.Write(lowBits, 3);

                    var bitflag = ss.Read(1);
                    os.Write(bitflag, 1);
                    if (bitflag != 0)
                    {
                        highBits = ss.Read(5);
                        os.Write(highBits, 5);
                    }

                    residueCascade[j] = highBits * 8 + lowBits;
                }

                for (var j = 0; j < residueClassifications; j++)
                {
                    for (var k = 0; k < 8; k++)
                    {
                        if ((residueCascade[j] & (1u << k)) != 0)
                        {
                            var residueBook = ss.Read(8);
                            os.Write(residueBook, 8);

                            if (residueBook >= codebookCount)
                            {
                                throw new ParseErrorStr("invalid residue book");
                            }
                        }
                    }
                }
            }

            // mapping count
            var mappingCountLess1 = ss.Read(6);
            var mappingCount = mappingCountLess1 + 1;
            os.Write(mappingCountLess1, 6);

            for (uint m = 0; m < mappingCount; m++)
            {
                // always mapping type 0, the only one
                os.Write(0, 16);

                var submapsFlag = ss.Read(1);
                os.Write(submapsFlag, 1);

                uint submaps = 1;
                if (submapsFlag != 0)
                {
                    var submapsLess1 = ss.Read(4);
                    submaps = submapsLess1 + 1;
                    os.Write(submapsLess1, 4);
                }

                var squarePolarFlag = ss.Read(1);
                os.Write(squarePolarFlag, 1);

                if (squarePolarFlag != 0)
                {
                    var couplingStepsLess1 = ss.Read(8);
                    var couplingSteps = couplingStepsLess1 + 1;
                    os.Write(couplingStepsLess1, 8);

                    var pairBits = WemCodebookLibrary.ILog((uint)(Channels - 1));
                    for (var j = 0; j < couplingSteps; j++)
                    {
                        var magnitude = ss.Read(pairBits);
                        var angle = ss.Read(pairBits);
                        os.Write(magnitude, pairBits);
                        os.Write(angle, pairBits);

                        if (angle == magnitude || magnitude >= Channels || angle >= Channels)
                        {
                            throw new ParseErrorStr("invalid coupling");
                        }
                    }
                }

                // a rare reserved field not removed by Ak!
                var mappingReserved = ss.Read(2);
                os.Write(mappingReserved, 2);
                if (mappingReserved != 0)
                {
                    throw new ParseErrorStr("mapping reserved field nonzero");
                }

                if (submaps > 1)
                {
                    for (var j = 0; j < Channels; j++)
                    {
                        var mappingMux = ss.Read(4);
                        os.Write(mappingMux, 4);

                        if (mappingMux >= submaps)
                        {
                            throw new ParseErrorStr("mapping_mux >= submaps");
                        }
                    }
                }

                for (var j = 0; j < submaps; j++)
                {
                    // Another! Unused time domain transform configuration placeholder!
                    var timeConfig = ss.Read(8);
                    os.Write(timeConfig, 8);

                    var floorNumber = ss.Read(8);
                    os.Write(floorNumber, 8);
                    if (floorNumber >= floorCount)
                    {
                        throw new ParseErrorStr("invalid floor mapping");
                    }

                    var residueNumber = ss.Read(8);
                    os.Write(residueNumber, 8);
                    if (residueNumber >= residueCount)
                    {
                        throw new ParseErrorStr("invalid residue mapping");
                    }
                }
            }

            // mode count
            var modeCountLess1 = ss.Read(6);
            var modeCount = (int)(modeCountLess1 + 1);
            os.Write(modeCountLess1, 6);

            modeBlockflag = new bool[modeCount];
            modeBits = WemCodebookLibrary.ILog((uint)(modeCount - 1));

            for (var i = 0; i < modeCount; i++)
            {
                var blockFlag = ss.Read(1);
                os.Write(blockFlag, 1);

                modeBlockflag[i] = blockFlag != 0;

                // only 0 valid for windowtype and transformtype
                os.Write(0, 16); // windowtype
                os.Write(0, 16); // transformtype

                var mapping = ss.Read(8);
                os.Write(mapping, 8);
                if (mapping >= mappingCount)
                {
                    throw new ParseErrorStr("invalid mode mapping");
                }
            }

            os.Write(1, 1); // framing
        }

        os.FlushPage();

        if ((ss.TotalBitsRead + 7) / 8 != setupSize)
        {
            throw new ParseErrorStr("didn't read exactly setup packet");
        }

        if (nextOffset != _dataOffset + (int)_firstAudioPacketOffset)
        {
            throw new ParseErrorStr("first audio packet doesn't follow setup packet");
        }

        return (modeBlockflag, modeBits);
    }

    private void GenerateOggHeaderWithTriad(WemBitWriter os)
    {
        // Header page triad
        var offset = _dataOffset + (int)_setupPacketOffset;

        // copy information packet
        var (_, size, granule, payloadOffset, nextOffset) = ReadPacket8(offset);
        if (granule != 0)
        {
            throw new ParseErrorStr("information packet granule != 0");
        }

        _stream.Seek(payloadOffset);
        var first = _stream.ReadByte();
        if (first != 1)
        {
            throw new ParseErrorStr("wrong type for information packet");
        }
        os.Write((uint)first, 8);
        if (size > 1)
        {
            os.WriteBytes(_stream.ReadExactly((int)size - 1));
        }

        // identification packet on its own page
        os.FlushPage();
        offset = nextOffset;

        // copy comment packet
        (_, size, granule, payloadOffset, nextOffset) = ReadPacket8(offset);
        if (granule != 0)
        {
            throw new ParseErrorStr("comment packet granule != 0");
        }

        _stream.Seek(payloadOffset);
        first = _stream.ReadByte();
        if (first != 3)
        {
            throw new ParseErrorStr("wrong type for comment packet");
        }
        os.Write((uint)first, 8);
        if (size > 1)
        {
            os.WriteBytes(_stream.ReadExactly((int)size - 1));
        }

        os.FlushPage();
        offset = nextOffset;

        // copy setup packet
        (_, size, granule, payloadOffset, nextOffset) = ReadPacket8(offset);
        _stream.Seek(payloadOffset);
        if (granule != 0)
        {
            throw new ParseErrorStr("setup packet granule != 0");
        }
        var ss = new WemBitReader(_stream);

        var c = ss.Read(8);
        if (c != 5)
        {
            throw new ParseErrorStr("wrong type for setup packet");
        }
        os.Write(c, 8);

        // 'vorbis'
        for (var i = 0; i < 6; i++)
        {
            c = ss.Read(8);
            os.Write(c, 8);
        }

        // codebook count
        var codebookCountLess1 = ss.Read(8);
        var codebookCount = codebookCountLess1 + 1;
        os.Write(codebookCountLess1, 8);

        var cbl = new WemCodebookLibrary();

        // rebuild codebooks
        for (uint i = 0; i < codebookCount; i++)
        {
            cbl.Copy(ss, os);
        }

        while (ss.TotalBitsRead < (long)size * 8)
        {
            var bit = ss.Read(1);
            os.Write(bit, 1);
        }

        os.FlushPage();
        offset = nextOffset;

        if (offset != _dataOffset + (int)_firstAudioPacketOffset)
        {
            throw new ParseErrorStr("first audio packet doesn't follow setup packet");
        }
    }
}
