using System.Buffers.Binary;
using System.Text;

namespace NeoXtractor.Core.Mesh;

/// <summary>
/// PMX converter. The original delegates serialization to pymeshio.pmx.writer;
/// this port reproduces that writer's output byte for byte for the model the
/// converter builds (default material + generated material, Bdef1/Bdef4).
/// </summary>
public static class PmxFormat
{
    public const string Name = "Polygon Model eXtended (PMX) Format";

    public const string Extension = ".pmx";

    private sealed class PmxWriter(MemoryStream stream)
    {
        public void WriteBytes(byte[] value) => stream.Write(value);

        public void WriteFloat(double value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteSingleLittleEndian(buffer, (float)value);
            stream.Write(buffer);
        }

        public void WriteInt(long value, int size)
        {
            switch (size)
            {
                case 1:
                    stream.WriteByte(unchecked((byte)(sbyte)value));
                    break;
                case 2:
                    Span<byte> two = stackalloc byte[2];
                    BinaryPrimitives.WriteInt16LittleEndian(two, unchecked((short)value));
                    stream.Write(two);
                    break;
                case 4:
                    Span<byte> four = stackalloc byte[4];
                    BinaryPrimitives.WriteInt32LittleEndian(four, unchecked((int)value));
                    stream.Write(four);
                    break;
                default:
                    throw new InvalidOperationException("invalid int uint size");
            }
        }

        /// <summary>
        /// PMX text: 4-byte byte length followed by the bytes. The converter calls
        /// pymeshio's writer with text encoding 1 (UTF-8).
        /// </summary>
        public void WriteText(string value)
        {
            var encoded = Encoding.UTF8.GetBytes(value);
            WriteInt(encoded.Length, 4);
            stream.Write(encoded);
        }

        public void WriteVector3(double x, double y, double z)
        {
            WriteFloat(x);
            WriteFloat(y);
            WriteFloat(z);
        }
    }

    public static byte[] Convert(MeshData mesh)
    {
        var oldToNew = new Dictionary<int, int>();
        var bonePool = new List<(string Name, double X, double Y, double Z, int Parent)>();

        if (mesh.HasBones)
        {
            var parentChild = new Dictionary<int, List<int>>();
            for (var i = 0; i < mesh.Bones.Parents.Count; i++)
            {
                var parent = mesh.Bones.Parents[i];
                if (!parentChild.TryGetValue(parent, out var children))
                {
                    children = [];
                    parentChild[parent] = children;
                }

                children.Add(i);
            }

            void BuildJoint(int index, int parentIndex)
            {
                var matrix = mesh.Bones.Matrix[index];
                bonePool.Add((mesh.Bones.Names[index], matrix[0, 3], matrix[1, 3], matrix[2, 3], parentIndex));
            }

            void DeepFirstSearch(int index, int[] pool, int parentIndex, int depth)
            {
                if (depth > 1000)
                {
                    throw new InvalidOperationException("maximum recursion depth exceeded");
                }

                pool[0]++;
                var currentNodeIndex = pool[0];
                oldToNew[index] = currentNodeIndex;
                BuildJoint(index, parentIndex);
                if (parentChild.TryGetValue(index, out var children))
                {
                    foreach (var child in children)
                    {
                        DeepFirstSearch(child, pool, currentNodeIndex, depth + 1);
                    }
                }
            }

            var rootIndex = mesh.Bones.Parents.IndexOf(-1);
            if (rootIndex < 0)
            {
                for (var i = 0; i < mesh.Bones.Names.Count; i++)
                {
                    oldToNew[i] = i;
                    var parent = i < mesh.Bones.Parents.Count ? mesh.Bones.Parents[i] : -1;
                    BuildJoint(i, parent != -1 ? parent : -1);
                }
            }
            else
            {
                DeepFirstSearch(rootIndex, [-1], -1, 0);
            }
        }
        else
        {
            bonePool.Add(("root", 0, 0, 0, -1));
            oldToNew[0] = 0;
        }

        using var stream = new MemoryStream();
        var writer = new PmxWriter(stream);

        var vertexIndexSize = GetArraySize(mesh.Mesh.Position.Count);
        var textureIndexSize = GetArraySize(0);
        var materialIndexSize = GetArraySize(2);
        var boneIndexSize = GetArraySize(bonePool.Count);
        var morphIndexSize = GetArraySize(0);
        var rigidbodyIndexSize = GetArraySize(0);

        writer.WriteBytes("PMX "u8.ToArray());
        writer.WriteFloat(2.0);
        writer.WriteInt(8, 1);
        writer.WriteInt(1, 1); // text encoding: UTF-8
        writer.WriteInt(0, 1); // extended UV
        writer.WriteInt(vertexIndexSize, 1);
        writer.WriteInt(textureIndexSize, 1);
        writer.WriteInt(materialIndexSize, 1);
        writer.WriteInt(boneIndexSize, 1);
        writer.WriteInt(morphIndexSize, 1);
        writer.WriteInt(rigidbodyIndexSize, 1);

        writer.WriteText("ExportedMesh_NeoXtractor");
        writer.WriteText("empty model");
        writer.WriteText("Created by NeoXtractor");
        writer.WriteText("created by pymeshio");

        // Vertices
        writer.WriteInt(mesh.Mesh.Position.Count, 4);
        for (var i = 0; i < mesh.Mesh.Position.Count; i++)
        {
            var position = mesh.Mesh.Position[i];
            var normal = mesh.Mesh.Normal[i];
            var uv = mesh.Mesh.Uv[i];
            writer.WriteVector3(position[0], position[1], position[2]);
            writer.WriteVector3(normal[0], normal[1], normal[2]);
            writer.WriteFloat(uv[0]);
            writer.WriteFloat(uv[1]);

            if (mesh.HasBones && i < mesh.Bones.Joints.Count)
            {
                var jointIndices = new List<int>();
                foreach (var jointIndex in mesh.Bones.Joints[i])
                {
                    jointIndices.Add(oldToNew.TryGetValue(jointIndex, out var mapped) ? mapped : 0);
                }

                while (jointIndices.Count < 4)
                {
                    jointIndices.Add(0);
                }

                var vertexWeights = i < mesh.Bones.Weights.Count
                    ? new List<double>(mesh.Bones.Weights[i])
                    : [1.0, 0.0, 0.0, 0.0];
                while (vertexWeights.Count < 4)
                {
                    vertexWeights.Add(0.0);
                }

                writer.WriteInt(2, 1); // Bdef4
                for (var j = 0; j < 4; j++)
                {
                    writer.WriteInt(jointIndices[j], boneIndexSize);
                }

                for (var j = 0; j < 4; j++)
                {
                    writer.WriteFloat(vertexWeights[j]);
                }
            }
            else
            {
                writer.WriteInt(0, 1); // Bdef1
                writer.WriteInt(0, boneIndexSize);
            }

            writer.WriteFloat(0.0); // edge factor
        }

        // Indices
        writer.WriteInt(mesh.Mesh.Face.Count * 3, 4);
        foreach (var face in mesh.Mesh.Face)
        {
            foreach (var index in face)
            {
                writer.WriteInt(index, vertexIndexSize);
            }
        }

        // Textures
        writer.WriteInt(0, 4);

        // Materials: pymeshio's default material followed by the generated one.
        writer.WriteInt(2, 4);
        WriteMaterial(
            writer, textureIndexSize,
            "\u30DE\u30C6\u30EA\u30A2\u30EB", "material",
            0.5, 0.5, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 0.0, 0.0, 0.0,
            "comment", 0);
        WriteMaterial(
            writer, textureIndexSize,
            "Material", "Material",
            1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0, 0.0, 0.0, 0.0,
            "Auto-Generated Material", mesh.Mesh.Face.Count * 3);

        // Bones
        writer.WriteInt(bonePool.Count, 4);
        foreach (var bone in bonePool)
        {
            writer.WriteText(bone.Name);
            writer.WriteText(bone.Name);
            writer.WriteVector3(bone.X, bone.Y, bone.Z);
            writer.WriteInt(bone.Parent, boneIndexSize);
            writer.WriteInt(0, 4); // layer
            writer.WriteInt(0x1A, 2); // can rotate | visible | manipulate
            writer.WriteVector3(0.0, 0.0, 0.0); // tail position
        }

        // Morphs
        writer.WriteInt(0, 4);

        // Display slots
        writer.WriteInt(2, 4);
        writer.WriteText("Root");
        writer.WriteText("Root");
        writer.WriteInt(1, 1);
        writer.WriteInt(1, 4);
        writer.WriteInt(0, 1);
        writer.WriteInt(0, boneIndexSize);
        writer.WriteText("Expression");
        writer.WriteText("Exp");
        writer.WriteInt(1, 1);
        writer.WriteInt(0, 4);

        // Rigid bodies and joints
        writer.WriteInt(0, 4);
        writer.WriteInt(0, 4);

        return stream.ToArray();
    }

    private static void WriteMaterial(
        PmxWriter writer,
        int textureIndexSize,
        string name,
        string englishName,
        double diffuseR,
        double diffuseG,
        double diffuseB,
        double alpha,
        double specularR,
        double specularG,
        double specularB,
        double specularFactor,
        double ambientR,
        double ambientG,
        double ambientB,
        string comment,
        int vertexCount)
    {
        writer.WriteText(name);
        writer.WriteText(englishName);
        writer.WriteVector3(diffuseR, diffuseG, diffuseB);
        writer.WriteFloat(alpha);
        writer.WriteVector3(specularR, specularG, specularB);
        writer.WriteFloat(specularFactor);
        writer.WriteVector3(ambientR, ambientG, ambientB);
        writer.WriteInt(0, 1); // flag
        writer.WriteFloat(0.0);
        writer.WriteFloat(0.0);
        writer.WriteFloat(0.0);
        writer.WriteFloat(1.0);
        writer.WriteFloat(0.0); // edge size
        writer.WriteInt(-1, textureIndexSize);
        writer.WriteInt(-1, textureIndexSize);
        writer.WriteInt(0, 1); // sphere mode
        writer.WriteInt(1, 1); // toon sharing flag
        writer.WriteInt(0, 1); // toon texture index
        writer.WriteText(comment);
        writer.WriteInt(vertexCount, 4);
    }

    private static int GetArraySize(int size) => size switch
    {
        < 128 => 1,
        < 32768 => 2,
        < 2147483647 => 4,
        _ => throw new InvalidOperationException($"invalid array_size: {size}"),
    };
}
