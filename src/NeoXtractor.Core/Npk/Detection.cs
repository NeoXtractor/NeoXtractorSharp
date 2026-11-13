using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Npk;

/// <summary>
/// Utilities for file format detection in NPK files, ported from core/npk/detection.py.
/// </summary>
public static partial class Detection
{
    // Detection is called twice per entry (source extension + final extension).
    // Cache on a full-content digest without retaining the payload itself.
    private static readonly Dictionary<(uint Flags, int Length, byte[] Digest), string> ExtCache = [];
    private const int ExtCacheMax = 262144;
    private static readonly Lock CacheGate = new();

    [GeneratedRegex(@"\d{1,3}:\d{2}:\d{2}[,.]\d{3}\s*-->\s*\d{1,3}:\d{2}:\d{2}[,.]\d{3}")]
    private static partial Regex SrtTiming();

    private static bool LooksLikeSrt(byte[] data)
    {
        // SRT subtitles: optional UTF-8 BOM, an index line, then a timing line.
        var start = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        var headLen = Math.Min(1200, data.Length - start);
        var span = data.AsSpan(start, headLen).TrimStart((ReadOnlySpan<byte>)" \t\r\n"u8);
        if (span.IsEmpty || !char.IsAsciiDigit((char)span[0]))
        {
            return false;
        }
        return SrtTiming().IsMatch(Encoding.Latin1.GetString(span));
    }

    public static bool IsBinary(byte[] data)
    {
        // Normally text files don't contain null bytes.
        var sample = Math.Min(4000, data.Length);
        for (var i = 0; i < sample; i++)
        {
            if (data[i] == 0)
            {
                return true;
            }
        }

        // Take a sample to check for binary data (strict UTF-8 decode).
        try
        {
            var probeLen = Math.Min(2048, data.Length);
            _ = new UTF8Encoding(false, throwOnInvalidBytes: true)
                .GetString(data, 0, probeLen);
        }
        catch (DecoderFallbackException)
        {
            return true;
        }
        return false;
    }

    private static bool Contains(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length)
        {
            return false;
        }
        return haystack.IndexOf(needle) >= 0;
    }

    private static string? GetBinaryExt(byte[] data)
    {
        // NBS: the first three bytes stay below 0x80, the fourth byte is 0x00,
        // and the header mentions "loop" within the first 100 bytes.
        if (data.Length >= 100
            && data[0] < 0x80 && data[1] < 0x80 && data[2] < 0x80 && data[3] == 0x00
            && Contains(data.AsSpan(0, 100), "loop"u8))
        {
            return "nbs";
        }
        if (StartsWith(data, 0xE3, 0x00, 0x00, 0x00)
            || StartsWith(data, 0x63, 0x00, 0x00, 0x00)
            || StartsWith(data, 0x4C, 0x0F, 0x00, 0x00)
            || StartsWith(data, 0x27, 0xE3, 0x00, 0x01))
        {
            return "pyc";
        }
        if (StartsWith(data, 0x13, 0xAB, 0xA1, 0x5C))
        {
            return "astc";
        }
        if (StartsWithAscii(data, "PVR"))
        {
            return "pvr";
        }
        if (StartsWith(data, 0x34, 0x80, 0xC8, 0xBB))
        {
            return "mesh";
        }
        if (StartsWithAscii(data, "DDS"))
        {
            return "dds";
        }
        if (StartsWithAt(data, 1, "KTX"))
        {
            return "ktx";
        }
        if (StartsWithAscii(data, "RIFF"))
        {
            // A RIFF/WAVE container is a Wwise media file; any "FEV" bytes inside
            // are just compressed audio data, not an FMOD event header.
            if (StartsWithAt(data, 8, "WAVE"))
            {
                return "wem";
            }
            if (Contains(data, "FEV"u8))
            {
                return "fev";
            }
        }
        if (SliceEqualsAscii(data, 0x34, 0x3B, "2.1.0.0")
            || StartsWith(data, 0x38, 0x00, 0x00, 0x00, 0x34, 0x00, 0x64, 0x00))
        {
            return "csb";
        }
        if (StartsWithAt(data, 4, "ftyp"))
        {
            return "mp4";
        }
        if (StartsWith(data, 0x01, 0x00, 0x05, 0x00, 0x00, 0x00))
        {
            return "foliage";
        }
        if (StartsWithAscii(data, "NEOXMESH"))
        {
            return "uimesh";
        }
        if (SliceEqualsAscii(data, data.Length - 18, 16, "TRUEVISION-XFILE")
            || StartsWith(data, 0x00, 0x00, 0x02)
            || StartsWith(data, 0x0D, 0x00, 0x02))
        {
            return "tga";
        }
        if (StartsWithAscii(data, "NFXO"))
        {
            return "nfx";
        }
        if (StartsWith(data, 0xC1, 0x59, 0x41, 0x0D))
        {
            if (Contains(data, "Material"u8))
            {
                return "mtg";
            }
            if (Contains(data, "SubMesh"u8))
            {
                return "gim";
            }
            if (Contains(data, "Anim"u8))
            {
                return "ags";
            }
            return "unknown1";
        }
        if (StartsWithAscii(data, "RAWANIMA"))
        {
            return "cpdanimation";
        }
        if (StartsWithAscii(data, "NEOXBIN1"))
        {
            return "uiprefab";
        }
        if (StartsWithAscii(data, "SKELETON"))
        {
            return "skeleton";
        }
        if (StartsWithAscii(data, "CompBlks"))
        {
            return "cbk";
        }
        if (StartsWithAscii(data, "BM"))
        {
            return "bmp";
        }
        if (StartsWithAscii(data, "blastmesh"))
        {
            return "blastmesh";
        }
        if (StartsWithAscii(data, "NVidia(r) GameWorks Blast(tm) v.1"))
        {
            return "blast";
        }
        if (StartsWithAscii(data, "CocosStudio-UI"))
        {
            return "coc";
        }
        if (StartsWithAscii(data, "hit"))
        {
            return "hit";
        }
        if (StartsWithAscii(data, "PKM"))
        {
            return "pkm";
        }
        if (StartsWithAscii(data, "clothasset"))
        {
            return "clothasset";
        }
        if (StartsWithAt(data, 1, "PNG"))
        {
            return "png";
        }
        if (StartsWithAscii(data, "FSB5"))
        {
            return "fsb";
        }
        if (StartsWithAscii(data, "VANT"))
        {
            return "vant";
        }
        if (StartsWithAscii(data, "MDMP"))
        {
            return "mdmp";
        }
        if (StartsWithAscii(data, "RGIS"))
        {
            return "gis";
        }
        if (StartsWithAscii(data, "NTRK"))
        {
            return "trk";
        }
        if (StartsWithAscii(data, "OggS"))
        {
            return "ogg";
        }
        if (StartsWith(data, 0xFF, 0xD8, 0xFF, 0xE1))
        {
            return "jpg";
        }
        if (StartsWithAscii(data, "BKHD"))
        {
            return "bnk";
        }
        if (StartsWithAscii(data, "8BPS"))
        {
            return "psd";
        }
        if (StartsWithAscii(data, "#HLB"))
        {
            return "hlb";
        }
        if (StartsWithAscii(data, "NXBI"))
        {
            return "npse";
        }
        if (StartsWithAscii(data, "NSXC"))
        {
            return "nsxc";
        }
        if (StartsWithAscii(data, "TZif"))
        {
            return "tzif";
        }
        if (StartsWithAt(data, 6, "JFIF"))
        {
            return "jfif";
        }
        // Faithful port: the Python original compares a 4-byte slice against a 5-byte
        // literal, so this branch never fires; kept for behaviour parity.
        if (data.Length >= 0x3F && data.AsSpan(0x3B, 4).SequenceEqual(new byte[] { 0xC5, 0x00, 0x00, 0x80, 0x3F }))
        {
            return "slpb";
        }
        if (Contains(data, new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x55, 0x55 }))
        {
            return "animation";
        }

        return null;
    }

    private static string? GetTextExt(byte[] data)
    {
        if (StartsWithAscii(data, "from typing import "))
        {
            return "pyi";
        }
        if (StartsWithAscii(data, "-----BEING PUBLIC KEY-----"))
        {
            return "pem";
        }
        if (data.Length < 100000000)
        {
            // NeoXML file detection
            if (Contains(data, "<Material"u8))
            {
                return "mtl";
            }
            if (Contains(data, "\"ctype\": \""u8))
            {
                return "cjson";
            }
            if (Contains(data, "<MaterialGroup"u8))
            {
                return "mtg";
            }
            if (Contains(data, "<MetaInfo"u8))
            {
                return "pvr.meta";
            }
            if (Contains(data, "SHEX"u8) && Contains(data, "OSGN"u8))
            {
                return "binary";
            }
            if (Contains(data, "<Section"u8))
            {
                return "sec";
            }
            if (Contains(data, "<SubMesh"u8))
            {
                return "gim";
            }
            if (Contains(data, "<FxGroup"u8))
            {
                return "sfx";
            }
            if (Contains(data, "\"AssetType\" : \"Animation\""u8))
            {
                return "animation";
            }
            if (Contains(data, "<Track"u8))
            {
                return "trackgroup";
            }
            if (Contains(data, "<Instances"u8))
            {
                return "decal";
            }
            if (Contains(data, "<Physics"u8))
            {
                return "col";
            }
            if (Contains(data, "<LODPolicy"u8) || Contains(data, "<LODProfile"u8))
            {
                return "lod";
            }
            if (Contains(data, "Type=\"Animation\""u8))
            {
                return "animation";
            }
            if (Contains(data, "DisableBakeLightProbe="u8))
            {
                return "prefab";
            }
            if (Contains(data, "<Scene"u8))
            {
                return "scn";
            }
            if (Contains(data, "\"ParticleSystemTemplate\""u8))
            {
                return "pse";
            }
            if (Contains(data, "<MainBody"u8))
            {
                return "nxcompute";
            }
            if (Contains(data, "<MapSkeletonToMeshBone"u8))
            {
                return "skeletonextra";
            }
            if (Contains(data, "<ShadingModel"u8))
            {
                return "nxshader";
            }
            if (Contains(data, "<BlastDynamic"u8))
            {
                return "blt";
            }
            if (Contains(data, "\"ParticleAudio\""u8))
            {
                return "psemusic";
            }
            if (Contains(data, "<BlendSpace"u8))
            {
                return Contains(data, "is2D=\"false\""u8) ? "blendspace1d" : "blendspace";
            }
            if (Contains(data, "<AnimationConfig"u8))
            {
                return "animconfig";
            }
            if (Contains(data, "<AnimationGraph"u8))
            {
                return "animgraph";
            }
            if (Contains(data, "<Head Type=\"Timeline\""u8))
            {
                return "timeline";
            }
            if (Contains(data, "<Chain"u8))
            {
                return "physicalbone";
            }
            if (Contains(data, "<PostProcess"u8))
            {
                return "postprocess";
            }
            if (Contains(data, "\"mesh_import_options\":{"u8))
            {
                return "nxmeta";
            }
            if (Contains(data, "<SceneConfig"u8))
            {
                return "scnex";
            }
            if (Contains(data, "<LocalPoints"u8))
            {
                return "localweather";
            }
            if (Contains(data, "GeoBatchHint=\"0\""u8))
            {
                return "gimext";
            }
            if (Contains(data, "\"AssetType\":\"HapticsData\""u8))
            {
                return "haptic";
            }
            if (Contains(data, "<LocalFogParams"u8))
            {
                return "localfogparams";
            }
            if (Contains(data, "<Audios"u8) || Contains(data, "<AudioSource"u8))
            {
                return "prefabaudio";
            }
            if (Contains(data, "\"ReferenceSkeleton"u8))
            {
                return "featureschema";
            }
            if (Contains(data, "<Relationships"u8))
            {
                return "xml.rels";
            }
            if (Contains(data, "<Waterfall"u8))
            {
                return "waterfall";
            }
            if (Contains(data, "\"ReferenceSkeletonPath\""u8))
            {
                return "mirrortable";
            }
            if (Contains(data, "<ClothAsset"u8))
            {
                return "clt";
            }
            if (Contains(data, "<plist"u8))
            {
                return "plist";
            }
            if (Contains(data, "<ShaderCompositor"u8) || Contains(data, "<ShaderFeature"u8)
                || Contains(data, "<ShaderIndexes"u8) || Contains(data, "<RenderTrigger"u8))
            {
                return "render";
            }
            if (Contains(data, "<SkeletonRig"u8))
            {
                return "skeletonrig";
            }
            if (Contains(data, "format: "u8) && Contains(data, "filter: "u8))
            {
                return "atlas";
            }
            if (Contains(data, "<ShaderCache"u8))
            {
                return "cache";
            }
            if (Contains(data, "char"u8) && Contains(data, "width="u8) && Contains(data, "height="u8))
            {
                return "fnt";
            }
            if (Contains(data, "<AllCaches"u8))
            {
                return "info";
            }
            if (Contains(data, "<AllPreloadCaches"u8))
            {
                return "list";
            }
            if (Contains(data, "<Remove_Files"u8))
            {
                return "map";
            }
            if (Contains(data, "<HLSL File=\""u8))
            {
                return "md5";
            }
            if (Contains(data, "<EnvParticle"u8))
            {
                return "envp";
            }
            if (Contains(data, "<TextureGroup"u8))
            {
                return "txg";
            }
            if (Contains(data, "?xml"u8))
            {
                return "xml";
            }
            if (Contains(data, "\"AssetType\" : \"Skeleton\""u8))
            {
                return "skeleton";
            }
            if (Contains(data, "\"Type\" : \"NewSpringAnimData\""u8))
            {
                return "stb";
            }
        }

        return null;
    }

    /// <summary>Get the file extension based on file signature (get_ext).</summary>
    public static string GetExt(byte[] data, NpkEntryDataFlags flags)
    {
        if (data.Length == 0)
        {
            return "empty";
        }

        var key = ((uint)flags, data.Length, SHA256.HashData(data));
        lock (CacheGate)
        {
            if (ExtCache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var ext = GetExtUncached(data, flags);
            if (ExtCache.Count < ExtCacheMax)
            {
                ExtCache[key] = ext;
            }
            return ext;
        }
    }

    private static string GetExtUncached(byte[] data, NpkEntryDataFlags flags)
    {
        if (LooksLikeSrt(data))
        {
            return "srt";
        }

        if ((flags & NpkEntryDataFlags.Text) != 0)
        {
            var ext = GetTextExt(data);
            if (ext is not null)
            {
                return ext;
            }
        }
        else
        {
            var ext = GetBinaryExt(data);
            if (ext is not null)
            {
                return ext;
            }
        }

        return "dat";
    }

    /// <summary>Categorize a file based on its extension (get_file_category).</summary>
    public static string GetFileCategory(string extension)
    {
        extension = extension.ToLowerInvariant();

        switch (extension)
        {
            // Textures
            case "bmp" or "gif" or "jpg" or "jpeg" or "png" or "pbm" or "pgm" or "ppm"
                or "xbm" or "xpm" or "tga" or "ico" or "tiff" or "dds" or "pvr"
                or "astc" or "ktx" or "ktx_low" or "cbk" or "psd":
                return NpkEntryFileCategories.Texture;
            // 3D Models
            case "mesh":
                return NpkEntryFileCategories.Mesh;
            case "bnk":
                return NpkEntryFileCategories.Bank;
            case "gim" or "mtg" or "ags" or "unknown1":
                return NpkEntryFileCategories.Xml;
            case "csb":
                return NpkEntryFileCategories.Csb;
            default:
                return NpkEntryFileCategories.Other;
        }
    }

    private static bool StartsWith(byte[] data, params byte[] pattern)
    {
        if (data.Length < pattern.Length)
        {
            return false;
        }
        return data.AsSpan(0, pattern.Length).SequenceEqual(pattern);
    }

    private static bool StartsWithAt(byte[] data, int offset, string ascii)
    {
        if (offset < 0 || offset + ascii.Length > data.Length)
        {
            return false;
        }
        for (var i = 0; i < ascii.Length; i++)
        {
            if (data[offset + i] != (byte)ascii[i])
            {
                return false;
            }
        }
        return true;
    }

    private static bool StartsWithAscii(byte[] data, string ascii) => StartsWithAt(data, 0, ascii);

    private static bool SliceEqualsAscii(byte[] data, int offset, int length, string ascii)
    {
        if (offset < 0 || length != ascii.Length || offset + length > data.Length)
        {
            return false;
        }
        for (var i = 0; i < length; i++)
        {
            if (data[offset + i] != (byte)ascii[i])
            {
                return false;
            }
        }
        return true;
    }
}
