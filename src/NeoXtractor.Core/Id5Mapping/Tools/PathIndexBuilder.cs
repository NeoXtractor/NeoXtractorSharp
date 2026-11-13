using System.Buffers.Binary;
using System.Text;
using NeoXtractor.Core.Hashing;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Id5Mapping.Tools;

/// <summary>
/// Builder for the bundled NXTR path index
/// (id5mapping/tools/build_path_index.py).
///
/// Layout: a compact hash table over xxh32(relative path, seed 163) with a
/// compressed name pool, so a (key, item) pair from the THFB tables resolves to
/// the original vfs path.
/// </summary>
public static class PathIndexBuilder
{
    public const uint SeedKey = 163;
    public const uint SeedItem = 16361;
    public const uint SeedG = 0x1234567;
    public const uint SeedF = 0x89ABCDEF;
    public const uint Empty = 0xFFFFFFFF;

    private const double Slack = 1.10;
    private const int Theta = 4;
    private const int NameGroups = 32;
    private const int HeaderLength = 8 + 18 * 4; // "<8s18I"

    private sealed class PathGroup
    {
        public List<string> Ordered { get; } = [];
        public HashSet<string> Seen { get; } = new(StringComparer.Ordinal);
    }

    private readonly record struct Record(string Name, int Dir, uint Key, string Path);

    /// <summary>Strip the package segment: &lt;pkg&gt;/&lt;rel&gt; -&gt; &lt;rel&gt;.</summary>
    public static string RelOf(string path)
    {
        var slash = path.IndexOf('/');
        return slash >= 0 ? path[(slash + 1)..] : path;
    }

    /// <summary>Build the index in memory; <paramref name="buildTime"/> is stored in the header.</summary>
    public static byte[] BuildIndex(IReadOnlyList<string> paths, uint buildTime)
    {
        var groups = new Dictionary<uint, PathGroup>();
        var keys = new List<uint>();
        var pathCount = 0;
        foreach (var path in paths)
        {
            if (string.IsNullOrEmpty(path))
            {
                continue;
            }
            var key = XxHash.Hash32(Encoding.UTF8.GetBytes(RelOf(path)), SeedKey);
            if (!groups.TryGetValue(key, out var group))
            {
                group = new PathGroup();
                groups[key] = group;
                keys.Add(key);
            }
            if (group.Seen.Add(path))
            {
                group.Ordered.Add(path);
                pathCount++;
            }
        }

        var n = keys.Count;
        var m = (int)(n * Slack) | 1;
        var bucketCount = Math.Max(1, n / Theta);
        Log.Debug($"Path index build: keys {n} paths {pathCount}");

        var gs = new uint[n];
        var fs = new uint[n];
        for (var i = 0; i < n; i++)
        {
            gs[i] = XxHash.Key(keys[i], SeedG);
            fs[i] = XxHash.Key(keys[i], SeedF);
        }
        var gm = new uint[n];
        var fm = new uint[n];
        for (var i = 0; i < n; i++)
        {
            gm[i] = gs[i] % (uint)m;
            fm[i] = fs[i] % (uint)m;
        }

        var buckets = new List<int>[bucketCount];
        for (var b = 0; b < bucketCount; b++)
        {
            buckets[b] = [];
        }
        for (var i = 0; i < n; i++)
        {
            buckets[(int)(gs[i] % (uint)bucketCount)].Add(i);
        }
        var order = Enumerable.Range(0, bucketCount)
            .OrderByDescending(b => buckets[b].Count)
            .ToList();

        var used = new bool[m];
        var dtab = new ushort[bucketCount];
        var slotIndex = new int[m];
        Array.Fill(slotIndex, -1);
        var overflow = 0;
        foreach (var b in order)
        {
            var idxs = buckets[b];
            if (idxs.Count == 0)
            {
                continue;
            }
            var assigned = -1;
            var hus = new int[idxs.Count];
            for (var d = 0; d < 200000; d++)
            {
                var ok = true;
                for (var t = 0; t < idxs.Count; t++)
                {
                    var i = idxs[t];
                    var hu = (int)(((ulong)gm[i] + (ulong)d * fm[i] % (ulong)m) % (ulong)m);
                    if (used[hu])
                    {
                        ok = false;
                        break;
                    }
                    hus[t] = hu;
                }
                if (!ok)
                {
                    continue;
                }
                assigned = d;
                for (var t = 0; t < idxs.Count; t++)
                {
                    used[hus[t]] = true;
                    slotIndex[hus[t]] = idxs[t];
                }
                break;
            }
            if (assigned < 0)
            {
                overflow += idxs.Count;
                continue;
            }
            if (assigned > ushort.MaxValue)
            {
                throw new InvalidOperationException("Path index displacement exceeds 16 bits");
            }
            dtab[b] = (ushort)assigned;
        }
        Log.Debug($"Path index build: chd overflow={overflow}");

        var dirs = new Dictionary<string, int>(StringComparer.Ordinal);
        var dirNames = new List<string>();
        var recs = new List<Record>(pathCount);
        foreach (var key in keys)
        {
            foreach (var path in groups[key].Ordered)
            {
                string prefix;
                string name;
                var slash = path.LastIndexOf('/');
                if (slash >= 0)
                {
                    prefix = path[..(slash + 1)];
                    name = path[(slash + 1)..];
                }
                else
                {
                    prefix = string.Empty;
                    name = path;
                }
                if (!dirs.TryGetValue(prefix, out var dir))
                {
                    dir = dirNames.Count;
                    dirs[prefix] = dir;
                    dirNames.Add(prefix);
                }
                recs.Add(new Record(name, dir, key, path));
            }
        }

        var dirCount = dirNames.Count;
        var didx = new uint[dirCount];
        using var pbuf = new MemoryStream();
        for (var dir = 0; dir < dirCount; dir++)
        {
            didx[dir] = (uint)pbuf.Length;
            var bytes = Encoding.UTF8.GetBytes(dirNames[dir]);
            pbuf.Write(bytes, 0, bytes.Length);
            pbuf.WriteByte(0);
        }
        Log.Debug($"Path index build: dirs {dirCount} buf {pbuf.Length}");

        recs.Sort(static (left, right) =>
        {
            var result = string.CompareOrdinal(left.Name, right.Name);
            if (result != 0)
            {
                return result;
            }
            result = left.Dir.CompareTo(right.Dir);
            if (result != 0)
            {
                return result;
            }
            result = left.Key.CompareTo(right.Key);
            return result != 0 ? result : string.CompareOrdinal(left.Path, right.Path);
        });

        var entOff = new uint[recs.Count];
        var entGid = new uint[recs.Count];
        var ngtab = new List<uint>();
        using var ebuf = new MemoryStream();
        var first = Array.Empty<byte>();
        var nameGroup = -1;
        for (var j = 0; j < recs.Count; j++)
        {
            var name = Encoding.UTF8.GetBytes(recs[j].Name);
            int lcp;
            byte[] suffix;
            if (j % NameGroups == 0)
            {
                first = name;
                nameGroup++;
                ngtab.Add((uint)ebuf.Length);
                lcp = 0;
                suffix = name;
            }
            else
            {
                var max = Math.Min(first.Length, name.Length);
                lcp = 0;
                while (lcp < max && first[lcp] == name[lcp])
                {
                    lcp++;
                }
                suffix = name[lcp..];
            }
            entOff[j] = (uint)ebuf.Length;
            entGid[j] = (uint)nameGroup;
            ebuf.WriteByte((byte)lcp);
            ebuf.Write(suffix, 0, suffix.Length);
            ebuf.WriteByte(0);
        }
        Log.Debug($"Path index build: names {recs.Count} groups {nameGroup + 1} buf {ebuf.Length}");

        var posOf = new Dictionary<(uint Key, string Path), int>(recs.Count);
        for (var j = 0; j < recs.Count; j++)
        {
            posOf[(recs[j].Key, recs[j].Path)] = j;
        }

        var slotRec = new uint[m];
        var slotGid = new ushort[m];
        var slotDir = new ushort[m];
        Array.Fill(slotRec, Empty);
        var ovf = new List<(uint Key, int Dir, uint Off)>();
        for (var i = 0; i < n; i++)
        {
            var key = keys[i];
            var ps = groups[key].Ordered.ToList();
            ps.Sort(StringComparer.Ordinal);
            var d = dtab[(int)(gs[i] % (uint)bucketCount)];
            var hu = (int)(((ulong)gm[i] + (ulong)d * fm[i] % (ulong)m) % (ulong)m);
            if (slotIndex[hu] != i)
            {
                foreach (var path in ps)
                {
                    var j = posOf[(key, path)];
                    ovf.Add((key, recs[j].Dir, entOff[j]));
                }
                continue;
            }
            var j0 = posOf[(key, ps[0])];
            slotRec[hu] = entOff[j0];
            slotGid[hu] = (ushort)entGid[j0];
            slotDir[hu] = (ushort)recs[j0].Dir;
            for (var index = 1; index < ps.Count; index++)
            {
                var j = posOf[(key, ps[index])];
                ovf.Add((key, recs[j].Dir, entOff[j]));
            }
        }
        ovf.Sort(static (left, right) =>
        {
            var result = left.Key.CompareTo(right.Key);
            if (result != 0)
            {
                return result;
            }
            result = left.Dir.CompareTo(right.Dir);
            return result != 0 ? result : left.Off.CompareTo(right.Off);
        });
        Log.Debug($"Path index build: ovf {ovf.Count}");

        var dtabOff = HeaderLength;
        var slotOff = dtabOff + 2 * bucketCount;
        var gidOff = slotOff + 4 * m;
        var dirOff = gidOff + 2 * m;
        var ngtOff = dirOff + 2 * m;
        var didxOff = ngtOff + 4 * ngtab.Count;
        var pbufOff = didxOff + 4 * dirCount;
        var ebufOff = pbufOff + (int)pbuf.Length;
        var ovfOff = ebufOff + (int)ebuf.Length;

        using var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("NXTR\0\0\0\0"u8);
            writer.Write((uint)n);
            writer.Write((uint)m);
            writer.Write((uint)bucketCount);
            writer.Write(SeedG);
            writer.Write(SeedF);
            writer.Write((uint)ngtab.Count);
            writer.Write((uint)dirCount);
            writer.Write((uint)ovf.Count);
            writer.Write((uint)dtabOff);
            writer.Write((uint)slotOff);
            writer.Write((uint)gidOff);
            writer.Write((uint)dirOff);
            writer.Write((uint)ngtOff);
            writer.Write((uint)didxOff);
            writer.Write((uint)pbufOff);
            writer.Write((uint)ebufOff);
            writer.Write((uint)ovfOff);
            writer.Write(buildTime);
        }
        foreach (var value in dtab)
        {
            WriteU16(output, value);
        }
        foreach (var value in slotRec)
        {
            WriteU32(output, value);
        }
        foreach (var value in slotGid)
        {
            WriteU16(output, value);
        }
        foreach (var value in slotDir)
        {
            WriteU16(output, value);
        }
        foreach (var value in ngtab)
        {
            WriteU32(output, value);
        }
        foreach (var value in didx)
        {
            WriteU32(output, value);
        }
        pbuf.Position = 0;
        pbuf.CopyTo(output);
        ebuf.Position = 0;
        ebuf.CopyTo(output);
        foreach (var (key, _, off) in ovf)
        {
            WriteU32(output, key);
        }
        foreach (var (_, dir, _) in ovf)
        {
            WriteU16(output, (ushort)dir);
        }
        foreach (var (_, _, off) in ovf)
        {
            WriteU32(output, off);
        }
        return output.ToArray();
    }

    /// <summary>Build the index from a path list and write it to <paramref name="outPath"/>.</summary>
    public static int BuildFromPaths(IReadOnlyList<string> paths, string outPath, uint? buildTime = null)
    {
        var data = BuildIndex(paths, buildTime ?? (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var full = Path.GetFullPath(outPath);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        File.WriteAllBytes(full, data);
        Log.Info($"Path index written: {full} ({data.Length} bytes)");
        return data.Length;
    }

    /// <summary>
    /// Build an index from a directory tree: every file becomes
    /// "&lt;directory name&gt;/&lt;relative path&gt;" with forward slashes.
    /// </summary>
    public static List<string> PathsFromDirectory(string directory)
    {
        var full = Path.GetFullPath(directory);
        var rootName = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var paths = new List<string>();
        foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(full, file).Replace('\\', '/');
            paths.Add(rootName.Length > 0 ? $"{rootName}/{relative}" : relative);
        }
        paths.Sort(StringComparer.Ordinal);
        return paths;
    }

    /// <summary>
    /// Build from a vfs path map (.json object or array) or a directory tree.
    /// </summary>
    public static int Build(string inputPath, string outPath)
    {
        if (Directory.Exists(inputPath))
        {
            return BuildFromPaths(PathsFromDirectory(inputPath), outPath);
        }
        if (!File.Exists(inputPath))
        {
            throw new ArgumentException($"Input not found: {inputPath}");
        }
        return BuildFromPaths(PathIndexJson.LoadPaths(inputPath), outPath);
    }

    private static void WriteU16(Stream stream, ushort value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteU32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }
}
