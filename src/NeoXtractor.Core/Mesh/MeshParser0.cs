using System.Buffers.Binary;
using System.Text;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Mesh;

/// <summary>Little-endian reader over a byte array, mirroring io.BytesIO + struct.unpack.</summary>
internal sealed class ByteReader(byte[] data)
{
    public int Position { get; set; }

    public int Length => data.Length;

    public byte ReadUInt8()
    {
        Ensure(1);
        return data[Position++];
    }

    public ushort ReadUInt16()
    {
        Ensure(2);
        var value = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(Position, 2));
        Position += 2;
        return value;
    }

    public short ReadInt16()
    {
        Ensure(2);
        var value = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(Position, 2));
        Position += 2;
        return value;
    }

    public uint ReadUInt32()
    {
        Ensure(4);
        var value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(Position, 4));
        Position += 4;
        return value;
    }

    public float ReadFloat()
    {
        Ensure(4);
        var value = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(Position, 4));
        Position += 4;
        return value;
    }

    public double ReadHalfFloat()
    {
        Ensure(2);
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(Position, 2));
        Position += 2;
        return (double)BitConverter.UInt16BitsToHalf(bits);
    }

    public byte[] ReadBytes(int count)
    {
        Ensure(count);
        var result = data.AsSpan(Position, count).ToArray();
        Position += count;
        return result;
    }

    /// <summary>Byte at the cursor, or 0 at/past EOF (avoids Python's endless loop).</summary>
    public byte PeekOrZero()
    {
        if (Position < 0 || Position >= data.Length)
        {
            return 0;
        }

        return data[Position++];
    }

    public void Seek(int offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => data.Length + offset,
        };
        if (target < 0)
        {
            throw new IOException("Negative seek position");
        }

        Position = target;
    }

    private void Ensure(int count)
    {
        if (Position < 0 || Position + count > data.Length)
        {
            throw new InvalidDataException(
                $"unpack requires a buffer of {count} bytes at offset {Position}");
        }
    }
}

/// <summary>
/// Standard NeoX mesh parser. Straight port of MeshParser0 / _parse_mesh_testing
/// in core/mesh_loader/parsers/new_parser.py, including its precedence quirks.
/// </summary>
public sealed class MeshParser0
{
    private const int MaxParentNode8 = 255;
    private const int MaxBoneCount = 20000;
    private const int MaxVertexCount = 500000;
    private const int MaxFaceCount = 250000;

    private delegate int ByteIntReader(ByteReader reader);

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public MeshData Parse(byte[] data)
    {
        var model = ParseMeshTesting(new ByteReader(data));
        return Standardize(model);
    }

    private sealed class RawModel
    {
        public int Version;
        public int Type;
        public int HasBones;
        public int BoneCount;
        public List<int> Parents = [];
        public List<string> Names = [];
        public List<Matrix4> Matrices = [];
        public List<int[]> Joints = [];
        public List<double[]> Weights = [];
        public int VertexCount;
        public int FaceCount;
        public int UvLayers;
        public List<double[]> Position = [];
        public List<double[]> Normal = [];
        public List<int[]> Face = [];
        public List<double[]> Uv = [];
    }

    private static MeshData Standardize(RawModel model)
    {
        var mesh = new Mesh
        {
            Vertexes = model.VertexCount,
            Faces = model.FaceCount,
        };
        mesh.Position.AddRange(model.Position);
        mesh.Normal.AddRange(model.Normal);
        mesh.Face.AddRange(model.Face);
        mesh.Uv.AddRange(model.Uv);

        var bones = new Bones { HasBones = model.HasBones };
        if (model.HasBones is 1 or 4)
        {
            bones.Parents.AddRange(model.Parents);
            bones.Names.AddRange(model.Names);
            bones.Matrix.AddRange(model.Matrices);
            bones.Count = model.BoneCount;
            bones.Joints.AddRange(model.Joints);
            bones.Weights.AddRange(model.Weights);
        }

        return new MeshData { Version = model.Version, Type = model.Type, Mesh = mesh, Bones = bones };
    }

    private RawModel ParseMeshTesting(ByteReader f)
    {
        var model = new RawModel();
        var maxParentNode = MaxParentNode8;
        ByteIntReader boneParentRead = reader => reader.ReadUInt8();
        Func<ByteReader, double> vertFloatRead = reader => reader.ReadFloat();
        ByteIntReader vertBoneRead = reader => reader.ReadUInt8();
        var totalUvData = 0;
        var meshesInsideData = 0;
        var extra = new List<(uint VertexCount, uint FaceCount, byte UvLayers, byte Unknown)>();

        _ = f.ReadUInt32(); // magic number
        model.Version = f.ReadUInt16();
        _ = f.ReadUInt16(); // always 0x0500
        model.HasBones = f.ReadUInt16();
        _ = f.ReadUInt16(); // always 0x0000
        Log.Info($"MESH: Version {model.Version} | Bone Type: {model.HasBones}");

        if (model.HasBones is 1 or 4)
        {
            model.BoneCount = f.ReadUInt16();
            if (model.Version == 4 && BonesIs16(f, model.BoneCount))
            {
                boneParentRead = reader => reader.ReadUInt16();
                maxParentNode = 65535;
            }

            if (model.BoneCount > MaxBoneCount)
            {
                throw new InvalidDataException(
                    $"Bone count {model.BoneCount} exceeds maximum limit of {MaxBoneCount}");
            }

            for (var i = 0; i < model.BoneCount; i++)
            {
                var parentNode = boneParentRead(f);
                model.Parents.Add(parentNode != maxParentNode ? parentNode : -1);
            }

            for (var i = 0; i < model.BoneCount; i++)
            {
                var boneName = f.ReadBytes(32);
                var decoded = StrictUtf8.GetString(boneName);
                model.Names.Add(decoded.Replace("\0", "").Replace(" ", "_"));
            }

            var boneExtraInfo = f.ReadUInt8();
            if (boneExtraInfo != 0)
            {
                f.Seek(28 * model.BoneCount, SeekOrigin.Current);
            }

            for (var i = 0; i < model.BoneCount; i++)
            {
                var values = new double[16];
                for (var k = 0; k < 16; k++)
                {
                    values[k] = f.ReadFloat();
                }

                model.Matrices.Add(new Matrix4(values));
            }

            // New "dummy_root" bone that all orphan bones link to.
            if (model.Parents.Count(p => p == -1) > 1)
            {
                var num = model.Parents.Count;
                for (var i = 0; i < model.Parents.Count; i++)
                {
                    if (model.Parents[i] == -1)
                    {
                        model.Parents[i] = num;
                    }
                }

                model.Parents.Add(-1);
                model.Names.Add("dummy_root");
                model.Matrices.Add(Matrix4.Identity);
            }

            var flag1 = f.ReadUInt8();
            if (flag1 != 0)
            {
                throw new InvalidDataException(
                    $"Unexpected _flag value {flag1} at position 0x{f.Position - 1:x}");
            }
        }

        var endingAddress = (int)f.ReadUInt32();
        f.Seek(endingAddress, SeekOrigin.Begin);
        var meshesInside = f.ReadUInt16();
        var multipleOffsets = new List<uint>();
        for (var i = 0; i < meshesInside; i++)
        {
            multipleOffsets.Add(f.ReadUInt32());
        }

        var mainDataOffset = (int)multipleOffsets[0];
        multipleOffsets.RemoveAt(0);

        if (meshesInside > 1)
        {
            foreach (var offset in multipleOffsets)
            {
                f.Seek((int)offset, SeekOrigin.Begin);
                var small = f.Position;
                var v = (int)f.ReadUInt32();
                f.Seek(v * 12, SeekOrigin.Current);
                v = (int)f.ReadUInt32();
                f.Seek(v * 2, SeekOrigin.Current);
                v = (int)f.ReadUInt32();
                f.Seek(v * 4, SeekOrigin.Current);
                meshesInsideData += f.Position - small + 1;
            }
        }

        f.Seek(mainDataOffset, SeekOrigin.Begin);

        uint vertexCount;
        uint faceCount;
        byte uvLayers;
        var secondGroupConsumed = false;
        while (true)
        {
            vertexCount = f.ReadUInt32();
            faceCount = f.ReadUInt32();
            uvLayers = f.ReadUInt8();
            var unknown = f.ReadUInt8();
            var mustBeOne = f.ReadUInt16();
            extra.Add((vertexCount, faceCount, uvLayers, unknown));
            if (mustBeOne == 1)
            {
                var secondGroupPosition = f.Position;
                vertexCount = f.ReadUInt32();
                faceCount = f.ReadUInt32();

                // Some 2026-era meshes repeat the header only once and jump straight to
                // the vertex buffer. Validate the second pair before trusting it, otherwise
                // the counts become garbage and the type detector rejects the whole mesh.
                var remaining = endingAddress - f.Position;
                var plausible =
                    vertexCount > 0 && faceCount > 0 &&
                    vertexCount <= MaxVertexCount && faceCount <= MaxFaceCount &&
                    (long)vertexCount * 12 + (long)faceCount * 6 <= remaining;
                if (!plausible)
                {
                    f.Seek(secondGroupPosition, SeekOrigin.Begin);
                    vertexCount = extra[^1].VertexCount;
                    faceCount = extra[^1].FaceCount;
                }
                else
                {
                    secondGroupConsumed = true;
                }

                break;
            }

            f.Seek(-2, SeekOrigin.Current);
        }

        foreach (var entry in extra)
        {
            totalUvData += (int)entry.VertexCount * entry.UvLayers;
        }

        // Temporary handling, remove if its problematic (kept verbatim).
        if (vertexCount * 2 == totalUvData && uvLayers == 1)
        {
            totalUvData = (int)vertexCount;
        }

        if (vertexCount == 0)
        {
            throw new InvalidDataException("Vertex count cannot be zero");
        }

        if (vertexCount > MaxVertexCount)
        {
            throw new InvalidDataException(
                $"Vertex count {vertexCount} exceeds maximum limit of {MaxVertexCount}");
        }

        if (faceCount == 0)
        {
            throw new InvalidDataException("Face count cannot be zero");
        }

        if (faceCount > MaxFaceCount)
        {
            throw new InvalidDataException(
                $"Face count {faceCount} exceeds maximum limit of {MaxFaceCount}");
        }

        var meshDataSize = endingAddress - f.Position;

        var (type, bytesToSkip) = IdentifyMeshType(
            meshDataSize,
            (int)vertexCount,
            (int)faceCount,
            meshesInsideData,
            totalUvData,
            model.HasBones,
            model.Version);

        // Some meshes repeat the vertex/face header but place the vertex buffer right
        // after it, so the size check is 8 bytes short. Retry with that slack; the read
        // position stays put, only the arithmetic changes.
        if (type == -1 && secondGroupConsumed)
        {
            var retry = IdentifyMeshType(
                meshDataSize + 8,
                (int)vertexCount,
                (int)faceCount,
                meshesInsideData,
                totalUvData,
                model.HasBones,
                model.Version);
            if (retry.Type != -1)
            {
                type = retry.Type;
                bytesToSkip = retry.BytesToSkip;
                Log.Info($"MESH: recovered header-repeat layout as type {type}");
            }
        }

        Log.Info(
            $"MESH: VERTS: {vertexCount} | FACES: {faceCount} | UV_DATA: {totalUvData} | " +
            $"UV_LAYERS: {(uvLayers == 0 ? "No" : uvLayers.ToString())} | TYPE: {type}");

        if (meshesInsideData != 0)
        {
            Log.Warning(
                $"MESH: This is a multiple mesh type ({meshesInside} splits ~ {meshesInsideData} extra bytes) - COMPATIBILITY NOT GURANTEED");
        }

        if (type == 100)
        {
            vertFloatRead = reader => reader.ReadHalfFloat();
            Log.Warning(
                "MESH: This mesh has a non-standard UV count - UV data, bone joints and bone weights will be missing!");
        }
        else if (type == -1)
        {
            throw new NotImplementedException("MESH: This mesh type is not yet implemented");
        }
        else if (type is 4 or 5)
        {
            vertFloatRead = reader => reader.ReadHalfFloat();
        }
        else if (type is 5 or 2 or 3)
        {
            vertBoneRead = reader => reader.ReadUInt16();
        }
        else if (type is 20 or 21 or 22 or 23)
        {
            f.Seek(bytesToSkip, SeekOrigin.Current);
            vertFloatRead = reader => reader.ReadInt16();
        }

        model.Type = type;

        model.Position = [];
        if (type is 20 or 21 or 22 or 23)
        {
            for (var i = 0; i < vertexCount; i++)
            {
                var x = Dequant(f.ReadInt16(), -3800.0, 3800.0);
                var y = Dequant(f.ReadInt16(), -3500.0, 3500.0);
                var z = Dequant(f.ReadInt16(), -6000.0, 6000.0);
                model.Position.Add([x, y, z]);
            }
        }
        else
        {
            for (var i = 0; i < vertexCount; i++)
            {
                var x = vertFloatRead(f);
                var y = vertFloatRead(f);
                var z = vertFloatRead(f);
                model.Position.Add([x, y, z]);
            }
        }

        model.Normal = [];
        if (type is 20 or 21 or 22 or 23)
        {
            for (var i = 0; i < vertexCount; i++)
            {
                var x = Dequant(f.ReadInt16(), -1.0, 1.0);
                var y = Dequant(f.ReadInt16(), -1.0, 1.0);
                var z = Dequant(f.ReadInt16(), -1.0, 1.0);
                model.Normal.Add([x, y, z]);
            }
        }
        else
        {
            for (var i = 0; i < vertexCount; i++)
            {
                var x = vertFloatRead(f);
                var y = vertFloatRead(f);
                var z = vertFloatRead(f);
                model.Normal.Add([x, y, z]);
            }
        }

        var flag = f.ReadUInt16();

        if (flag == 1 && type is (4 or 5 or 7 or 100))
        {
            f.Seek((int)vertexCount * 6, SeekOrigin.Current);
        }
        else if (type is 20 or 21 or 22 or 23)
        {
            f.Seek((int)vertexCount * 8 - 2, SeekOrigin.Current);
        }
        else if (flag == 1)
        {
            f.Seek((int)vertexCount * 12, SeekOrigin.Current);
        }
        else if (flag > 1)
        {
            f.Seek(flag * 4, SeekOrigin.Current);
        }

        model.Face = [];
        for (var i = 0; i < faceCount; i++)
        {
            var v1 = f.ReadUInt16();
            var v2 = f.ReadUInt16();
            var v3 = f.ReadUInt16();
            model.Face.Add([v1, v2, v3]);
        }

        if (type == 21)
        {
            f.Seek((int)vertexCount * 4, SeekOrigin.Current);
        }
        else if (type == 23)
        {
            totalUvData /= 2;
        }

        model.Uv = [];
        if (uvLayers != 0 && type != 100)
        {
            for (var i = 0; i < totalUvData; i++)
            {
                model.Uv.Add([f.ReadFloat(), f.ReadFloat()]);
            }
        }
        else
        {
            for (var i = 0; i < vertexCount; i++)
            {
                model.Uv.Add([0.0, 0.0]);
            }
        }

        // NOTE: the mixed or/and below is deliberate; it reproduces new_parser.py.
        if (model.HasBones == 1 || (model.HasBones == 4 && type != 100))
        {
            model.Joints = [];
            for (var i = 0; i < vertexCount; i++)
            {
                model.Joints.Add([vertBoneRead(f), vertBoneRead(f), vertBoneRead(f), vertBoneRead(f)]);
            }

            model.Weights = [];
            for (var i = 0; i < vertexCount; i++)
            {
                model.Weights.Add([f.ReadFloat(), f.ReadFloat(), f.ReadFloat(), f.ReadFloat()]);
            }
        }
        else if (model.HasBones == 1 || (model.HasBones == 4 && type == 100))
        {
            model.Joints = [];
            model.Weights = [];
            for (var i = 0; i < vertexCount; i++)
            {
                model.Joints.Add([0, 0, 0, 0]);
                model.Weights.Add([0.0, 0.0, 0.0, 0.0]);
            }
        }

        if (type is 20 or 21)
        {
            var minX = model.Position.Min(p => p[0]);
            var minY = model.Position.Min(p => p[1]);
            var minZ = model.Position.Min(p => p[2]);
            var maxX = model.Position.Max(p => p[0]);
            var maxY = model.Position.Max(p => p[1]);
            var maxZ = model.Position.Max(p => p[2]);
            for (var i = 0; i < vertexCount; i++)
            {
                var current = model.Position[i];
                model.Position[i] =
                [
                    Dequant((int)current[0], minX, maxX),
                    Dequant((int)current[1], minY, maxY),
                    Dequant((int)current[2], minZ, maxZ),
                ];
            }
        }

        model.VertexCount = (int)vertexCount;
        model.FaceCount = (int)faceCount;
        model.UvLayers = uvLayers;
        return model;
    }

    /// <summary>Port of identify_mesh_type().</summary>
    internal static (int Type, int BytesToSkip) IdentifyMeshType(
        long size,
        int vertexCount,
        int faceCount,
        int meshesInsideData,
        int uvTotalData,
        int boneType,
        int version)
    {
        long test;
        uvTotalData *= 8;
        size -= meshesInsideData;

        if (boneType is 1 or 4)
        {
            size -= 20L * vertexCount;
        }

        switch (boneType)
        {
            case 0 or 1:
                test = size - (long)vertexCount * 24 - (long)faceCount * 6 - uvTotalData - 2;
                if (test == 0 || test == 32)
                {
                    return (1, 0);
                }

                test -= (long)vertexCount * 12;
                if (test == 0 || test == 32)
                {
                    return (1, 0);
                }

                test -= (long)vertexCount * 4;
                if (test > 0 && test < vertexCount - 1)
                {
                    return (2, 0);
                }

                test -= (long)vertexCount * 4;
                if (test > 0 && test < vertexCount - 1)
                {
                    return (3, 0);
                }

                if (version == 4)
                {
                    return (-1, 0);
                }

                break;

            case 3 or 4:
                test = size - (long)vertexCount * 12 - (long)faceCount * 6 - uvTotalData - 2;
                if (test == 0 || test == 32)
                {
                    return (4, 0);
                }

                test -= (long)vertexCount * 4;
                if (test == 0 || test == 32)
                {
                    return (5, 0);
                }

                test -= (long)vertexCount * 2;
                if (test == 0 || test == 32)
                {
                    return (4, 0);
                }

                test -= (long)vertexCount * 4;
                if (test == 0 || test == 32)
                {
                    return (5, 0);
                }

                if (version == 7)
                {
                    test = size - (long)vertexCount * 20 - (long)faceCount * 6 - uvTotalData / 2;
                    if (test >= 0 && test < vertexCount - 1)
                    {
                        return (22, (int)test);
                    }

                    test -= (long)vertexCount * 4;
                    if (test >= 0 && test < vertexCount - 1)
                    {
                        return (23, (int)test);
                    }

                    test = size - (long)vertexCount * 20 - (long)faceCount * 6 - uvTotalData;
                    if (test >= 0 && test < vertexCount - 1)
                    {
                        return (20, (int)test);
                    }

                    test -= (long)vertexCount * 4;
                    if (test >= 0 && test < vertexCount - 1)
                    {
                        return (21, (int)test);
                    }
                }

                return (100, 0);

            default:
                return (-98, 0);
        }

        return (-99, 0);
    }

    /// <summary>Port of bones_is_16().</summary>
    private static bool BonesIs16(ByteReader f, int bones)
    {
        var ret = f.Position;
        f.Seek(bones, SeekOrigin.Current);
        var count = 0;
        while (f.PeekOrZero() != 0)
        {
            count++;
        }

        if (count == 0 || count > 32)
        {
            f.Seek(ret, SeekOrigin.Begin);
            return true;
        }

        while (f.PeekOrZero() == 0)
        {
            count++;
        }

        f.Seek(ret, SeekOrigin.Begin);
        return count != 31;
    }

    /// <summary>Port of dequant().</summary>
    internal static double Dequant(int value, double minFloat, double maxFloat)
    {
        var normalized = (value + 32768) / 65535.0;
        return minFloat + (normalized * (maxFloat - minFloat));
    }
}
