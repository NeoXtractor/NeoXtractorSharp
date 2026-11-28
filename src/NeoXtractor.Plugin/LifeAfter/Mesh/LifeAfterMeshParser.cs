using System.Text;
using NeoXtractor.Core.Mesh;
using MeshGeometry = NeoXtractor.Core.Mesh.Mesh;

namespace NeoXtractor.Plugin.LifeAfter.Mesh;

internal sealed class LifeAfterMeshParser : IMeshParser
{
    private const uint MeshMagic = 0xBBC88034;
    private const ushort Version = 4;
    private const ushort Format = 5;
    private const int MaxU16Vertices = ushort.MaxValue + 1;
    private const int MaxUvLayers = 8;

    private readonly record struct Submesh(int VertexCount, int FaceCount, int UvLayers, int ColorStreams);

    public MeshData Parse(byte[] data)
    {
        var reader = new MeshBinaryReader(data);
        if (reader.ReadUInt32() != MeshMagic || reader.ReadUInt16() != Version || reader.ReadUInt16() != Format)
        {
            throw new InvalidDataException("Unsupported LifeAfter mesh header.");
        }

        var bones = ReadBones(reader);
        var tableOffset = reader.ReadUInt32();
        var geometryOffset = reader.Position;
        var geometryEnd = ReadPrimaryGeometryEnd(reader, tableOffset, geometryOffset);
        reader.Position = geometryOffset;

        var sections = ReadSubmeshes(reader, geometryEnd);
        var vertexCount = ReadVertexCount(reader);
        var faceCount = reader.ReadUInt32();
        if (sections.Sum(section => section.VertexCount) != vertexCount ||
            sections.Sum(section => (long)section.FaceCount) != faceCount)
        {
            throw new InvalidDataException("LifeAfter mesh section totals do not match the geometry.");
        }

        var uvCount = sections.Sum(section => (long)section.VertexCount * section.UvLayers);
        var colorCount = sections.Sum(section => (long)section.VertexCount * section.ColorStreams);
        var attributesEnd = reader.Position + 24L + 12L * vertexCount + 2 + 6L * faceCount + 4 * (uvCount + colorCount);
        if (attributesEnd > geometryEnd)
        {
            throw new InvalidDataException("LifeAfter mesh vertex attributes exceed the geometry section.");
        }

        var mesh = new MeshGeometry { Vertexes = vertexCount, Faces = (int)faceCount };
        ReadGeometry(reader, mesh, sections);
        reader.Position = (int)attributesEnd;
        if (bones.Count > 0)
        {
            ReadWeights(reader, bones, vertexCount, geometryEnd);
        }
        if (reader.Position != geometryEnd)
        {
            throw new InvalidDataException("Unrecognized data at the end of the LifeAfter mesh geometry.");
        }

        return new MeshData { Version = Version, Type = 1, Mesh = mesh, Bones = bones };
    }

    private static Bones ReadBones(MeshBinaryReader reader)
    {
        var mode = reader.ReadUInt16();
        if (mode == 0)
        {
            return new Bones();
        }
        if (mode != 1)
        {
            throw new InvalidDataException($"Unsupported LifeAfter mesh skin mode {mode}.");
        }

        var count = reader.ReadUInt16();
        if (count is 0 or > byte.MaxValue || 97L * count + 1 > reader.Length - reader.Position)
        {
            throw new InvalidDataException("Invalid LifeAfter mesh bone count.");
        }

        var bones = new Bones { HasBones = mode, Count = count };
        for (var bone = 0; bone < count; bone++)
        {
            var parent = reader.ReadUInt8();
            if (parent != byte.MaxValue && (parent >= count || parent == bone))
            {
                throw new InvalidDataException("LifeAfter mesh bone parent is out of range.");
            }
            bones.Parents.Add(parent == byte.MaxValue ? -1 : parent);
        }
        for (var bone = 0; bone < count; bone++)
        {
            var name = reader.ReadBytes(32);
            var end = Array.IndexOf(name, (byte)0);
            bones.Names.Add(Encoding.UTF8.GetString(name, 0, end < 0 ? name.Length : end));
        }

        if (reader.ReadUInt8() != 0)
        {
            reader.Position += count * 28;
        }
        for (var bone = 0; bone < count; bone++)
        {
            var matrix = new double[16];
            for (var component = 0; component < matrix.Length; component++)
            {
                matrix[component] = ReadFinite(reader.ReadFloat());
            }
            bones.Matrix.Add(new Matrix4(matrix));
        }
        return bones;
    }

    private static int ReadPrimaryGeometryEnd(MeshBinaryReader reader, uint tableOffset, int geometryOffset)
    {
        if (tableOffset <= geometryOffset || tableOffset > reader.Length - 6)
        {
            throw new InvalidDataException("LifeAfter mesh section table is out of range.");
        }
        reader.Position = (int)tableOffset;
        var count = reader.ReadUInt16();
        if (count == 0 || count * 4 > reader.Length - reader.Position || reader.ReadUInt32() != geometryOffset)
        {
            throw new InvalidDataException("Invalid LifeAfter mesh section table.");
        }

        var previous = (uint)geometryOffset;
        var geometryEnd = tableOffset;
        for (var section = 1; section < count; section++)
        {
            var offset = reader.ReadUInt32();
            if (offset <= previous || offset >= tableOffset)
            {
                throw new InvalidDataException("LifeAfter mesh sections overlap or exceed their bounds.");
            }
            if (section == 1)
            {
                geometryEnd = offset;
            }
            previous = offset;
        }
        return (int)geometryEnd;
    }

    private static List<Submesh> ReadSubmeshes(MeshBinaryReader reader, int geometryEnd)
    {
        var sections = new List<Submesh>();
        var vertices = 0;
        while (reader.Position <= geometryEnd - 20)
        {
            var vertexCount = ReadVertexCount(reader);
            var faceCount = reader.ReadUInt32();
            var uvLayers = reader.ReadUInt8();
            var colorStreams = reader.ReadUInt8();
            vertices += vertexCount;
            if (vertices > MaxU16Vertices || faceCount > (geometryEnd - reader.Position) / 6 ||
                uvLayers > MaxUvLayers || colorStreams > 1)
            {
                throw new InvalidDataException("Invalid LifeAfter mesh section counts.");
            }

            sections.Add(new Submesh(vertexCount, (int)faceCount, uvLayers, colorStreams));
            var marker = reader.ReadUInt16();
            if (marker == 1)
            {
                return sections;
            }
            reader.Position -= sizeof(ushort);
        }
        throw new InvalidDataException("LifeAfter mesh section descriptors are incomplete.");
    }

    private static void ReadGeometry(MeshBinaryReader reader, MeshGeometry mesh, List<Submesh> sections)
    {
        var maxX = ReadFinite(reader.ReadFloat());
        var maxY = ReadFinite(reader.ReadFloat());
        var maxZ = ReadFinite(reader.ReadFloat());
        var minX = ReadFinite(reader.ReadFloat());
        var minY = ReadFinite(reader.ReadFloat());
        var minZ = ReadFinite(reader.ReadFloat());
        if (maxX < minX || maxY < minY || maxZ < minZ)
        {
            throw new InvalidDataException("Invalid LifeAfter mesh bounds.");
        }
        for (var vertex = 0; vertex < mesh.Vertexes; vertex++)
        {
            mesh.Position.Add([
                minX + (maxX - minX) * reader.ReadUInt16() / ushort.MaxValue,
                minY + (maxY - minY) * reader.ReadUInt16() / ushort.MaxValue,
                minZ + (maxZ - minZ) * reader.ReadUInt16() / ushort.MaxValue,
            ]);
        }
        for (var vertex = 0; vertex < mesh.Vertexes; vertex++)
        {
            mesh.Normal.Add([ReadFinite(reader.ReadHalfFloat()), ReadFinite(reader.ReadHalfFloat()),
                ReadFinite(reader.ReadHalfFloat())]);
        }
        if (reader.ReadUInt16() != 0)
        {
            throw new InvalidDataException("Unsupported LifeAfter mesh tangent stream.");
        }
        for (var face = 0; face < mesh.Faces; face++)
        {
            var a = reader.ReadUInt16();
            var b = reader.ReadUInt16();
            var c = reader.ReadUInt16();
            if (a >= mesh.Vertexes || b >= mesh.Vertexes || c >= mesh.Vertexes)
            {
                throw new InvalidDataException("LifeAfter mesh face index is out of range.");
            }
            mesh.Face.Add([a, b, c]);
        }

        var layerCount = Math.Max(1, sections.Max(section => section.UvLayers));
        for (var layer = 1; layer < layerCount; layer++)
        {
            mesh.AdditionalUvLayers.Add(new List<double[]>(mesh.Vertexes));
        }
        foreach (var section in sections)
        {
            for (var layer = 0; layer < layerCount; layer++)
            {
                var target = layer == 0 ? mesh.Uv : mesh.AdditionalUvLayers[layer - 1];
                for (var vertex = 0; vertex < section.VertexCount; vertex++)
                {
                    target.Add(layer < section.UvLayers
                        ? [ReadFinite(reader.ReadHalfFloat()), ReadFinite(reader.ReadHalfFloat())]
                        : [0, 0]);
                }
            }
        }
    }

    private static void ReadWeights(MeshBinaryReader reader, Bones bones, int vertexCount, int geometryEnd)
    {
        if (geometryEnd - reader.Position < 5 || reader.ReadUInt8() != 1)
        {
            throw new InvalidDataException("Unsupported LifeAfter mesh bone palette.");
        }
        var paletteSize = reader.ReadUInt16();
        var paletteCount = reader.ReadUInt16();
        if (paletteCount is 0 or > 256 || paletteSize != 4 * paletteCount ||
            geometryEnd - reader.Position != paletteSize + 7L * vertexCount + 32)
        {
            throw new InvalidDataException("Invalid LifeAfter mesh skin section length.");
        }
        var palette = reader.ReadBytes(paletteSize);
        var groups = reader.ReadBytes(vertexCount);
        for (var vertex = 0; vertex < vertexCount; vertex++)
        {
            var group = groups[vertex];
            if (group >= paletteCount)
            {
                throw new InvalidDataException("LifeAfter mesh bone palette index is out of range.");
            }

            int w0 = reader.ReadUInt16(), w1 = reader.ReadUInt16(), w2 = reader.ReadUInt16();
            var w3 = Math.Max(0, ushort.MaxValue - w0 - w1 - w2);
            var weights = new double[] { w0, w1, w2, w3 };
            var joints = new int[4];
            var total = 0.0;
            for (var influence = 0; influence < 4; influence++)
            {
                var joint = palette[group * 4 + influence];
                if (joint == byte.MaxValue)
                {
                    weights[influence] = 0;
                    continue;
                }
                if (joint >= bones.Count)
                {
                    throw new InvalidDataException("LifeAfter mesh bone index is out of range.");
                }
                joints[influence] = joint;
                total += weights[influence];
            }
            if (total == 0)
            {
                throw new InvalidDataException("LifeAfter mesh vertex has no skin weights.");
            }
            for (var influence = 0; influence < 4; influence++)
            {
                weights[influence] /= total;
            }
            bones.Joints.Add(joints);
            bones.Weights.Add(weights);
        }
        reader.Position += 32;
    }

    private static int ReadVertexCount(MeshBinaryReader reader)
    {
        var count = reader.ReadUInt32();
        if (count is 0 or > MaxU16Vertices)
        {
            throw new InvalidDataException("Invalid LifeAfter mesh vertex count.");
        }
        return (int)count;
    }

    private static double ReadFinite(double value) => double.IsFinite(value)
        ? value : throw new InvalidDataException("LifeAfter mesh contains a non-finite attribute.");
}
