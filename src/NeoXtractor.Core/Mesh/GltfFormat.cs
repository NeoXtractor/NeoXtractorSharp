using System.Text;

namespace NeoXtractor.Core.Mesh;

/// <summary>glTF 2.0 converter (port of mesh_converter/formats/gltf.py).</summary>
public static class GltfFormat
{
    public const string Name = "glTF 2.0 (GLTF) Format";

    public const string Extension = ".gltf";

    private sealed class BoneNode
    {
        public required string Name { get; init; }

        public required double[] Matrix { get; init; }

        public List<int>? Children { get; set; }
    }

    public static byte[] Convert(MeshData mesh)
    {
        var positionData = new List<double>();
        foreach (var position in mesh.Mesh.Position)
        {
            positionData.AddRange(position);
        }

        var normalData = new List<double>();
        foreach (var normal in mesh.Mesh.Normal)
        {
            normalData.AddRange(normal);
        }

        var uvData = new List<double>();
        foreach (var uv in mesh.Mesh.Uv)
        {
            uvData.AddRange(uv);
        }

        var faceData = new List<int>();
        foreach (var face in mesh.Mesh.Face)
        {
            faceData.AddRange(face);
        }

        var positionBytes = DataPackers.PackFloatArray(positionData);
        var normalBytes = DataPackers.PackFloatArray(normalData);
        var uvBytes = DataPackers.PackFloatArray(uvData);
        var faceBytes = DataPackers.PackUInt32Array(faceData);

        var positionOffset = 0;
        var normalOffset = positionOffset + positionBytes.Length;
        var uvOffset = normalOffset + normalBytes.Length;
        var faceOffset = uvOffset + uvBytes.Length;

        var bufferData = new List<byte>(positionBytes.Length + normalBytes.Length + uvBytes.Length + faceBytes.Length);
        bufferData.AddRange(positionBytes);
        bufferData.AddRange(normalBytes);
        bufferData.AddRange(uvBytes);
        bufferData.AddRange(faceBytes);

        var boneNodes = new List<BoneNode>();
        var armatureChildren = new List<int> { 2 };
        List<int>? joints = null;
        var rootNode = 0;
        var skeleton = 0;
        byte[]? jointBytes = null;
        byte[]? weightBytes = null;
        byte[]? inverseMatrixBytes = null;

        if (mesh.HasBones)
        {
            var boneCount = Math.Min(mesh.Bones.Parents.Count, mesh.Bones.Names.Count);
            for (var i = 0; i < boneCount; i++)
            {
                var parentIndex = mesh.Bones.Parents[i];
                boneNodes.Add(new BoneNode
                {
                    Name = mesh.Bones.Names[i],
                    Matrix = mesh.Bones.Matrix[i].FlattenTransposed(),
                });

                var nodeIndex = i + 3;
                if (parentIndex == -1)
                {
                    armatureChildren.Add(nodeIndex);
                    skeleton = nodeIndex;
                    rootNode = nodeIndex;
                }
                else if (parentIndex < boneNodes.Count)
                {
                    boneNodes[parentIndex].Children ??= [];
                    boneNodes[parentIndex].Children!.Add(nodeIndex);
                }

                joints ??= [];
                joints.Add(nodeIndex);
            }

            joints ??= [];

            var jointIndicesData = new List<int>();
            foreach (var jointList in mesh.Bones.Joints)
            {
                foreach (var joint in jointList)
                {
                    jointIndicesData.Add(joint is 255 or 65535 ? rootNode : joint);
                }
            }

            var weightsData = new List<double>();
            foreach (var weightList in mesh.Bones.Weights)
            {
                weightsData.AddRange(weightList);
            }

            var inverseMatrixData = new List<double>();
            foreach (var matrix in mesh.Bones.Matrix)
            {
                inverseMatrixData.AddRange(matrix.FlattenTransposed());
            }

            jointBytes = DataPackers.PackUInt16Array(jointIndicesData);
            weightBytes = DataPackers.PackFloatArray(weightsData);
            inverseMatrixBytes = DataPackers.PackFloatArray(inverseMatrixData);
            bufferData.AddRange(jointBytes);
            bufferData.AddRange(weightBytes);
            bufferData.AddRange(inverseMatrixBytes);
        }

        var nodes = new StringBuilder();
        nodes.Append("[{\"name\":\"NeoXMesh\",\"children\":[1]}");
        nodes.Append(",{\"name\":\"ArmatureNode\",\"children\":");
        PythonJson.AppendIntArray(nodes, armatureChildren);
        nodes.Append("},{\"name\":\"Mesh\",\"mesh\":0");
        if (mesh.HasBones)
        {
            nodes.Append(",\"skin\":0");
        }

        nodes.Append('}');
        foreach (var node in boneNodes)
        {
            nodes.Append(",{\"name\":");
            PythonJson.AppendString(nodes, node.Name);
            nodes.Append(",\"matrix\":");
            PythonJson.AppendFloatArray(nodes, node.Matrix);
            if (node.Children is { Count: > 0 })
            {
                nodes.Append(",\"children\":");
                PythonJson.AppendIntArray(nodes, node.Children);
            }

            nodes.Append('}');
        }

        nodes.Append(']');

        var builder = new StringBuilder();
        builder.Append("{\"asset\":{\"version\":\"2.0\",\"generator\":\"Custom Mesh Exporter\"}");
        builder.Append(",\"scenes\":[{\"nodes\":[0]}],\"scene\":0");
        builder.Append(",\"nodes\":").Append(nodes);

        builder.Append(",\"meshes\":[{\"name\":\"Mesh\",\"primitives\":[{\"attributes\":{\"POSITION\":0,\"NORMAL\":1,\"TEXCOORD_0\":2");
        if (mesh.HasBones)
        {
            builder.Append(",\"JOINTS_0\":4,\"WEIGHTS_0\":5");
        }

        builder.Append("},\"indices\":3,\"mode\":4}]}]");

        builder.Append(",\"accessors\":[");
        AppendAccessor(builder, 0, 5126, mesh.VertexCount, "VEC3", PositionMin(positionData), PositionMax(positionData));
        builder.Append(',');
        AppendAccessor(builder, 1, 5126, mesh.VertexCount, "VEC3", [-1.0, -1.0, -1.0], [1.0, 1.0, 1.0]);
        builder.Append(',');
        AppendAccessor(builder, 2, 5126, mesh.UvCount, "VEC2", [0.0, 0.0], [1.0, 1.0]);
        builder.Append(',');
        AppendAccessor(builder, 3, 5125, mesh.FaceCount * 3, "SCALAR", null, null);
        if (mesh.HasBones)
        {
            builder.Append(',');
            AppendAccessor(builder, 4, 5123, mesh.Mesh.Vertexes, "VEC4", null, null);
            builder.Append(',');
            AppendAccessor(builder, 5, 5126, mesh.Mesh.Vertexes, "VEC4", null, null);
            builder.Append(',');
            AppendAccessor(builder, 6, 5126, mesh.Bones.Count, "MAT4", null, null);
        }

        builder.Append(']');

        builder.Append(",\"bufferViews\":[");
        AppendBufferView(builder, positionOffset, positionBytes.Length);
        builder.Append(',');
        AppendBufferView(builder, normalOffset, normalBytes.Length);
        builder.Append(',');
        AppendBufferView(builder, uvOffset, uvBytes.Length);
        builder.Append(',');
        AppendBufferView(builder, faceOffset, faceBytes.Length);
        if (mesh.HasBones)
        {
            var jointIndicesOffset = faceOffset + faceBytes.Length;
            var weightsOffset = jointIndicesOffset + jointBytes!.Length;
            var inverseMatrixOffset = weightsOffset + weightBytes!.Length;
            builder.Append(',');
            AppendBufferView(builder, jointIndicesOffset, jointBytes.Length);
            builder.Append(',');
            AppendBufferView(builder, weightsOffset, weightBytes.Length);
            builder.Append(',');
            AppendBufferView(builder, inverseMatrixOffset, inverseMatrixBytes!.Length);
        }

        builder.Append(']');

        if (mesh.HasBones)
        {
            builder.Append(",\"skins\":[{\"name\":\"ArmatureSkin\",\"joints\":");
            PythonJson.AppendIntArray(builder, joints!);
            builder.Append(",\"skeleton\":").Append(skeleton).Append("}]");
        }

        var base64 = System.Convert.ToBase64String(bufferData.ToArray());
        builder.Append(",\"buffers\":[{\"uri\":\"data:application/octet-stream;base64,")
            .Append(base64)
            .Append("\",\"byteLength\":")
            .Append(bufferData.Count)
            .Append("}]}");

        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    private static void AppendAccessor(
        StringBuilder builder,
        int bufferView,
        int componentType,
        int count,
        string type,
        double[]? min,
        double[]? max)
    {
        builder.Append("{\"bufferView\":").Append(bufferView)
            .Append(",\"componentType\":").Append(componentType)
            .Append(",\"count\":").Append(count)
            .Append(",\"type\":");
        PythonJson.AppendString(builder, type);
        if (min is not null)
        {
            builder.Append(",\"min\":");
            PythonJson.AppendFloatArray(builder, min);
        }

        if (max is not null)
        {
            builder.Append(",\"max\":");
            PythonJson.AppendFloatArray(builder, max);
        }

        builder.Append('}');
    }

    private static void AppendBufferView(StringBuilder builder, int offset, int length) =>
        builder.Append("{\"buffer\":0,\"byteOffset\":").Append(offset)
            .Append(",\"byteLength\":").Append(length).Append('}');

    private static double[] PositionMin(List<double> data) =>
    [
        Stride(data, 0).Min(),
        Stride(data, 1).Min(),
        Stride(data, 2).Min(),
    ];

    private static double[] PositionMax(List<double> data) =>
    [
        Stride(data, 0).Max(),
        Stride(data, 1).Max(),
        Stride(data, 2).Max(),
    ];

    private static IEnumerable<double> Stride(List<double> data, int offset)
    {
        for (var i = offset; i < data.Count; i += 3)
        {
            yield return data[i];
        }
    }
}
