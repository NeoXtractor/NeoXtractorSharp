using System.Buffers.Binary;
using System.Text;
using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Mesh;

/// <summary>
/// Parser for the NeoX mesh v4 "115-bit per vertex" layout used by EggParty
/// (port of core/mesh_loader/parsers/eggparty.py).
/// </summary>
public sealed class EggPartyMeshParser
{
    private sealed class Header
    {
        public int HasBones;
        public int BoneCount;
        public List<int> Parents = [];
        public List<string> Names = [];
        public List<Matrix4> Matrices = [];
        public int EndOffset;
        public List<(uint VertexCount, uint FaceCount, byte UvLayers, byte ColorLength)> Submeshes = [];
        public int VertexCount;
        public int FaceCount;
        public int DataStart;
    }

    /// <summary>Version tag of the float-per-vertex layout (0x0100).</summary>
    private const int FloatLayoutVersion = 256;

    public MeshData Parse(byte[] data)
    {
        if (data.Length >= 16
            && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0, 4)) == EggPartyLayout.MeshMagic
            && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4, 2)) == FloatLayoutVersion)
        {
            return ParseFloatLayout(data);
        }

        var header = ReadHeader(data);

        var vertexCount = header.VertexCount;
        var faceCount = header.FaceCount;
        var dataStart = header.DataStart;
        var endOffset = header.EndOffset;

        long uvTotal = 0;
        long colorTotal = 0;
        foreach (var submesh in header.Submeshes)
        {
            uvTotal += (long)submesh.UvLayers * submesh.VertexCount;
            colorTotal += (long)submesh.ColorLength * submesh.VertexCount;
        }

        var uvSize = (int)(4 * uvTotal);
        var colorSize = (int)(4 * colorTotal);
        var tailSize = 12 * vertexCount + 32;

        // Positions are 64 bits per vertex and always come first. What follows
        // is a per-vertex attribute block whose width depends on which
        // attributes the asset carries: 51 bits for the 115-bit character
        // layout, 24 bits for the lighter prop layout. Both are tried and the
        // candidate whose sections end exactly on endOffset wins.
        var facesOffset = -1;
        var hasTail = false;
        int[,]? faces = null;
        foreach (var candidate in FacesOffsetCandidates(dataStart, vertexCount, faceCount, uvSize, colorSize, tailSize, endOffset))
        {
            if (candidate < dataStart || candidate + faceCount * 6 > data.Length)
            {
                continue;
            }

            var remainder = endOffset - (candidate + faceCount * 6 + uvSize + colorSize);
            if (remainder != 0 && remainder != tailSize)
            {
                continue;
            }

            var decoded = EggPartyLayout.DecodeFaces(Slice(data, candidate, candidate + faceCount * 6), faceCount);
            var minIndex = int.MaxValue;
            var maxIndex = int.MinValue;
            var inRange = true;
            foreach (var index in decoded)
            {
                if (index < 0 || index >= vertexCount)
                {
                    inRange = false;
                    break;
                }

                minIndex = Math.Min(minIndex, index);
                maxIndex = Math.Max(maxIndex, index);
            }

            // A run of zero bytes decodes to all-zero faces and passes the range
            // check, so an offset that lands in padding used to win over the real
            // face block. A genuine triangle list always references >1 vertex.
            if (!inRange || minIndex == maxIndex)
            {
                continue;
            }

            facesOffset = candidate;
            hasTail = remainder == tailSize;
            faces = decoded;
            break;
        }

        if (facesOffset < 0 || faces is null)
        {
            throw new InvalidDataException("no consistent section layout");
        }

        var uvOffset = facesOffset + faceCount * 6;
        var positions = EggPartyLayout.DecodePositions(Slice(data, dataStart, dataStart + 8 * vertexCount), vertexCount);

        var uv = EggPartyLayout.DecodeUv(Slice(data, uvOffset, uvOffset + uvSize), (int)uvTotal);
        if (uv is null)
        {
            uv = new double[vertexCount, 2];
        }

        var joints = new int[vertexCount, 4];
        var weights = new double[vertexCount, 4];
        if (hasTail && header.HasBones is 1 or 4)
        {
            var tailOffset = uvOffset + uvSize + colorSize;
            var tail = Slice(data, tailOffset, tailOffset + tailSize);
            var rawJoints = new int[vertexCount, 12];
            for (var i = 0; i < vertexCount * 12; i++)
            {
                rawJoints[i / 12, i % 12] = tail[i];
            }

            var boneLimit = Math.Max(header.BoneCount, 1);
            var rawWeights = new double[vertexCount, 4];
            for (var vertex = 0; vertex < vertexCount; vertex++)
            {
                for (var k = 0; k < 4; k++)
                {
                    var index = rawJoints[vertex, k];
                    var bad = index < 0 || index >= boneLimit;
                    joints[vertex, k] = bad ? 0 : index;
                    rawWeights[vertex, k] = bad
                        ? 0.0
                        : BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(4 + (vertex * 4 + k) * 2, 2));
                }
            }

            for (var vertex = 0; vertex < vertexCount; vertex++)
            {
                var total = rawWeights[vertex, 0] + rawWeights[vertex, 1] + rawWeights[vertex, 2] + rawWeights[vertex, 3];
                if (total == 0)
                {
                    total = 1.0;
                }

                for (var k = 0; k < 4; k++)
                {
                    weights[vertex, k] = rawWeights[vertex, k] / total;
                }
            }
        }

        var normals = new double[vertexCount, 3];
        for (var face = 0; face < faceCount; face++)
        {
            var i0 = faces[face, 0];
            var i1 = faces[face, 1];
            var i2 = faces[face, 2];
            double ax = positions[i1, 0] - positions[i0, 0];
            double ay = positions[i1, 1] - positions[i0, 1];
            double az = positions[i1, 2] - positions[i0, 2];
            double bx = positions[i2, 0] - positions[i0, 0];
            double by = positions[i2, 1] - positions[i0, 1];
            double bz = positions[i2, 2] - positions[i0, 2];
            var nx = ay * bz - az * by;
            var ny = az * bx - ax * bz;
            var nz = ax * by - ay * bx;
            for (var k = 0; k < 3; k++)
            {
                var index = faces[face, k];
                normals[index, 0] += nx;
                normals[index, 1] += ny;
                normals[index, 2] += nz;
            }
        }

        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            var length = Math.Sqrt(
                normals[vertex, 0] * normals[vertex, 0] +
                normals[vertex, 1] * normals[vertex, 1] +
                normals[vertex, 2] * normals[vertex, 2]);
            if (length == 0)
            {
                length = 1.0;
            }

            normals[vertex, 0] /= length;
            normals[vertex, 1] /= length;
            normals[vertex, 2] /= length;
        }

        Log.Info($"MESH: v4/115-bit | VERTS: {vertexCount} | FACES: {faceCount} | UV: {uvTotal}");

        var mesh = new Mesh { Vertexes = vertexCount, Faces = faceCount };
        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            mesh.Position.Add([positions[vertex, 0], positions[vertex, 1], positions[vertex, 2]]);
            mesh.Normal.Add([normals[vertex, 0], normals[vertex, 1], normals[vertex, 2]]);
        }

        for (var face = 0; face < faceCount; face++)
        {
            mesh.Face.Add([faces[face, 0], faces[face, 1], faces[face, 2]]);
        }

        for (var i = 0; i < uv.GetLength(0); i++)
        {
            mesh.Uv.Add([uv[i, 0], uv[i, 1]]);
        }

        var bones = new Bones
        {
            HasBones = header.HasBones != 0 ? 1 : 0,
            Count = header.BoneCount,
        };
        bones.Parents.AddRange(header.Parents);
        bones.Names.AddRange(header.Names);
        bones.Matrix.AddRange(header.Matrices);
        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            bones.Joints.Add([joints[vertex, 0], joints[vertex, 1], joints[vertex, 2], joints[vertex, 3]]);
            bones.Weights.Add([weights[vertex, 0], weights[vertex, 1], weights[vertex, 2], weights[vertex, 3]]);
        }

        return new MeshData { Version = 4, Type = 1, Mesh = mesh, Bones = bones };
    }

    /// <summary>
    /// Candidate offsets for the face block. The Python reference uses the
    /// 115-bit stride unconditionally; that is tried first so assets with a
    /// degenerate all-zero candidate near endOffset cannot shadow the real
    /// block. endOffset-derived offsets then cover the lighter 24-bit prop
    /// layout, followed by the two fixed strides as a last resort.
    /// </summary>
    private static IEnumerable<int> FacesOffsetCandidates(
        int dataStart,
        int vertexCount,
        int faceCount,
        int uvSize,
        int colorSize,
        int tailSize,
        int endOffset)
    {
        yield return dataStart + (EggPartyLayout.BitsPerVertex * vertexCount + 16) / 8;
        var tail = faceCount * 6 + uvSize + colorSize;
        yield return endOffset - tail - tailSize;
        yield return endOffset - tail;
        yield return dataStart + 11 * vertexCount + 1;
        yield return dataStart + 11 * vertexCount;
    }

    /// <summary>
    /// Version 256 stores every vertex attribute as plain floats instead of the
    /// bit-packed v4 blocks: position and normal float3 blocks, a u16 tag, a
    /// tangent float3 block, u16 face indices and a per-vertex UV/colour tail.
    /// </summary>
    private MeshData ParseFloatLayout(byte[] data)
    {
        var header = ReadFloatHeader(data);
        var vertexCount = header.VertexCount;
        var faceCount = header.FaceCount;
        var dataStart = header.DataStart;

        var normalOffset = dataStart + 12 * vertexCount;
        var flagOffset = normalOffset + 12 * vertexCount;
        var tangentOffset = flagOffset + 2;
        var facesOffset = tangentOffset + 12 * vertexCount;
        var uvOffset = facesOffset + 6 * faceCount;
        if (uvOffset > data.Length)
        {
            throw new InvalidDataException("v256 section blocks overran the file");
        }

        var positions = new double[vertexCount, 3];
        var normals = new double[vertexCount, 3];
        var normalTotal = 0.0;
        for (var index = 0; index < vertexCount * 3; index++)
        {
            positions[index / 3, index % 3] =
                BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(dataStart + index * 4, 4));
            var normal = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(normalOffset + index * 4, 4));
            if (!float.IsFinite(normal))
            {
                normal = 0.0f;
            }

            normals[index / 3, index % 3] = normal;
            normalTotal += Math.Abs(normal);
        }

        var faces = new int[faceCount, 3];
        for (var index = 0; index < faceCount * 3; index++)
        {
            var value = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(facesOffset + index * 2, 2));
            if (value >= vertexCount)
            {
                throw new InvalidDataException("v256 face index out of range");
            }

            faces[index / 3, index % 3] = value;
        }

        // The tail holds one float2 per UV layer, layer-major inside each
        // submesh range, followed by optional 32-bit vertex colours.
        var uvs = new List<double[]>(vertexCount);
        var cursor = uvOffset;
        foreach (var submesh in header.Submeshes)
        {
            for (var layer = 0; layer < submesh.UvLayers; layer++)
            {
                for (var vertex = 0; vertex < submesh.VertexCount; vertex++)
                {
                    if (cursor + 8 > data.Length)
                    {
                        uvs.Add([0.0, 0.0]);
                        cursor += 8;
                        continue;
                    }

                    var u = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(cursor, 4));
                    var v = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(cursor + 4, 4));
                    uvs.Add([float.IsFinite(u) ? u : 0.0, float.IsFinite(v) ? v : 0.0]);
                    cursor += 8;
                }
            }

            cursor += (int)(4L * submesh.ColorLength * submesh.VertexCount);
        }

        if (normalTotal < 1e-6)
        {
            ComputeFaceNormals(positions, faces, normals, vertexCount, faceCount);
        }

        Log.Info($"MESH: v256/float | VERTS: {vertexCount} | FACES: {faceCount} | UV: {uvs.Count}");

        var mesh = new Mesh { Vertexes = vertexCount, Faces = faceCount };
        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            mesh.Position.Add([positions[vertex, 0], positions[vertex, 1], positions[vertex, 2]]);
            mesh.Normal.Add([normals[vertex, 0], normals[vertex, 1], normals[vertex, 2]]);
        }

        for (var face = 0; face < faceCount; face++)
        {
            mesh.Face.Add([faces[face, 0], faces[face, 1], faces[face, 2]]);
        }

        foreach (var uv in uvs)
        {
            mesh.Uv.Add(uv);
        }

        var bones = new Bones
        {
            HasBones = header.HasBones != 0 ? 1 : 0,
            Count = header.BoneCount,
        };
        bones.Parents.AddRange(header.Parents);
        bones.Names.AddRange(header.Names);
        bones.Matrix.AddRange(header.Matrices);
        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            bones.Joints.Add([0, 0, 0, 0]);
            bones.Weights.Add([1.0, 0.0, 0.0, 0.0]);
        }

        return new MeshData { Version = FloatLayoutVersion, Type = 1, Mesh = mesh, Bones = bones };
    }

    private static void ComputeFaceNormals(
        double[,] positions,
        int[,] faces,
        double[,] normals,
        int vertexCount,
        int faceCount)
    {
        for (var face = 0; face < faceCount; face++)
        {
            var i0 = faces[face, 0];
            var i1 = faces[face, 1];
            var i2 = faces[face, 2];
            double ax = positions[i1, 0] - positions[i0, 0];
            double ay = positions[i1, 1] - positions[i0, 1];
            double az = positions[i1, 2] - positions[i0, 2];
            double bx = positions[i2, 0] - positions[i0, 0];
            double by = positions[i2, 1] - positions[i0, 1];
            double bz = positions[i2, 2] - positions[i0, 2];
            var nx = ay * bz - az * by;
            var ny = az * bx - ax * bz;
            var nz = ax * by - ay * bx;
            for (var k = 0; k < 3; k++)
            {
                var index = faces[face, k];
                normals[index, 0] += nx;
                normals[index, 1] += ny;
                normals[index, 2] += nz;
            }
        }

        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            var length = Math.Sqrt(
                normals[vertex, 0] * normals[vertex, 0] +
                normals[vertex, 1] * normals[vertex, 1] +
                normals[vertex, 2] * normals[vertex, 2]);
            if (length == 0)
            {
                length = 1.0;
            }

            normals[vertex, 0] /= length;
            normals[vertex, 1] /= length;
            normals[vertex, 2] /= length;
        }
    }

    /// <summary>
    /// Walks the v256 header. Bone blocks carry only names and matrices (no
    /// parent table), so their length has to be derived; every plausible
    /// offset is scored against the known tail sizes and the tightest fit wins.
    /// </summary>
    private Header ReadFloatHeader(byte[] data)
    {
        var boneExist = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8, 4));
        var header = new Header { HasBones = boneExist };
        var candidates = new List<int>();

        if (boneExist != 0)
        {
            var boneCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12, 2));
            header.BoneCount = boneCount;
            var namesStart = 14;
            var namesEnd = namesStart + boneCount * 32;
            if (namesEnd > data.Length)
            {
                throw new InvalidDataException("v256 bone block overran the file");
            }

            for (var i = 0; i < boneCount; i++)
            {
                header.Names.Add(ReadBoneName(data, namesStart + i * 32));
                header.Parents.Add(-1);
            }

            var matrixStart = namesEnd + 1 + 28 * boneCount;
            if (matrixStart + 64L * boneCount > data.Length)
            {
                throw new InvalidDataException("v256 bone matrices overran the file");
            }

            for (var i = 0; i < boneCount; i++)
            {
                var values = new double[16];
                for (var k = 0; k < 16; k++)
                {
                    values[k] = BinaryPrimitives.ReadSingleLittleEndian(
                        data.AsSpan(matrixStart + (i * 16 + k) * 4, 4));
                }

                header.Matrices.Add(new Matrix4(values));
            }

            var after = matrixStart + 64 * boneCount;
            for (var extra = 1; extra <= 8; extra++)
            {
                candidates.Add(after + extra);
            }
        }
        else
        {
            candidates.Add(16);
        }

        var bestStart = -1;
        var bestRemainder = long.MaxValue;
        foreach (var start in candidates)
        {
            if (!TryReadFloatSubmeshes(data, start, out var submeshes, out var afterTable))
            {
                continue;
            }

            if (afterTable + 8 > data.Length)
            {
                continue;
            }

            var vertexCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(afterTable, 4));
            var faceCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(afterTable + 4, 4));
            if (vertexCount <= 0 || vertexCount > 1_000_000 || faceCount <= 0 || faceCount > 2_000_000)
            {
                continue;
            }

            long tail = 0;
            foreach (var submesh in submeshes)
            {
                tail += (long)submesh.VertexCount * (8L * submesh.UvLayers + 4L * submesh.ColorLength);
            }

            var expected = afterTable + 8L + 12L * vertexCount * 3 + 2 + 6L * faceCount + tail;
            if (expected > data.Length)
            {
                continue;
            }

            var remainder = data.Length - expected;
            if (remainder >= bestRemainder)
            {
                continue;
            }

            bestRemainder = remainder;
            bestStart = start;
        }

        if (bestStart < 0)
        {
            throw new InvalidDataException("v256 submesh table not found");
        }

        if (!TryReadFloatSubmeshes(data, bestStart, out var chosen, out var tableEnd))
        {
            throw new InvalidDataException("v256 submesh table not found");
        }

        header.Submeshes.AddRange(chosen);
        header.VertexCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(tableEnd, 4));
        header.FaceCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(tableEnd + 4, 4));
        header.DataStart = tableEnd + 8;
        header.EndOffset = data.Length;
        return header;
    }

    private static bool TryReadFloatSubmeshes(
        byte[] data,
        int start,
        out List<(uint VertexCount, uint FaceCount, byte UvLayers, byte ColorLength)> submeshes,
        out int end)
    {
        submeshes = [];
        var p = start;
        while (true)
        {
            if (p + 2 > data.Length)
            {
                end = p;
                return false;
            }

            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p, 2)) == 1)
            {
                end = p + 2;
                return true;
            }

            if (p + 10 > data.Length || submeshes.Count > 4096)
            {
                end = p;
                return false;
            }

            var vertexCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p, 4));
            var faceCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p + 4, 4));
            if (vertexCount > 1_000_000 || faceCount > 2_000_000)
            {
                end = p;
                return false;
            }

            submeshes.Add((vertexCount, faceCount, data[p + 8], data[p + 9]));
            p += 10;
        }
    }

    private static string ReadBoneName(byte[] data, int start)
    {
        var raw = data.AsSpan(start, 32);
        var terminator = raw.IndexOf((byte)0);
        if (terminator >= 0)
        {
            raw = raw[..terminator];
        }

        return Encoding.UTF8.GetString(raw).Replace(" ", "_");
    }

    private Header ReadHeader(byte[] data)
    {
        if (data.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0, 4)) != EggPartyLayout.MeshMagic)
        {
            throw new InvalidDataException("not a NeoX mesh file");
        }

        var version = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4, 2));
        if (version != 4)
        {
            throw new InvalidDataException($"unsupported mesh version {version}");
        }

        var boneExist = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8, 4));
        var p = 12;
        var header = new Header { HasBones = boneExist };
        if (boneExist != 0)
        {
            if (boneExist > 1)
            {
                // Other games prefix the bone block with a small lookup table.
                var count = data[p];
                p += 3 + count * 4;
            }

            var boneCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p, 2));
            header.BoneCount = boneCount;
            p += 2;
            for (var i = 0; i < boneCount; i++)
            {
                var value = data[p + i];
                header.Parents.Add(value == 0xFF ? -1 : value);
            }

            p += boneCount;
            for (var i = 0; i < boneCount; i++)
            {
                var start = p + i * 32;
                var raw = data.AsSpan(start, 32);
                var terminator = raw.IndexOf((byte)0);
                if (terminator >= 0)
                {
                    raw = raw[..terminator];
                }

                header.Names.Add(Encoding.UTF8.GetString(raw).Replace(" ", "_"));
            }

            p += boneCount * 32;
            if (data[p] != 0)
            {
                p += 28 * boneCount;
            }

            p += 1;
            for (var i = 0; i < boneCount; i++)
            {
                var values = new double[16];
                for (var k = 0; k < 16; k++)
                {
                    values[k] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(p + (i * 16 + k) * 4, 4));
                }

                header.Matrices.Add(new Matrix4(values));
            }

            p += 64 * boneCount;
            p += 1; // flag after the bone block, always 0
        }

        header.EndOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p, 4));
        p += 4;

        while (true)
        {
            if (p + 10 > data.Length)
            {
                throw new InvalidDataException("submesh table overran the file");
            }

            if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p, 2)) == 1)
            {
                p += 2;
                break;
            }

            header.Submeshes.Add((
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p + 4, 4)),
                data[p + 8],
                data[p + 9]));
            p += 10;
        }

        header.VertexCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p, 4));
        header.FaceCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p + 4, 4));
        header.DataStart = p + 8;

        return header;
    }

    /// <summary>Python slice semantics: clamp to the array instead of throwing.</summary>
    private static byte[] Slice(byte[] data, int start, int end)
    {
        start = Math.Clamp(start, 0, data.Length);
        end = Math.Clamp(end, start, data.Length);
        return data.AsSpan(start, end - start).ToArray();
    }
}
