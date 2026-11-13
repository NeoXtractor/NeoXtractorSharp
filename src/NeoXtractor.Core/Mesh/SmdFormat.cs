using System.Text;

namespace NeoXtractor.Core.Mesh;

/// <summary>Valve SMD converter (port of mesh_converter/formats/smd.py).</summary>
public static class SmdFormat
{
    public const string Name = "Source Model Data (SMD) Format";

    public const string Extension = ".smd";

    public static byte[] Convert(MeshData mesh, bool flipUv = false)
    {
        var builder = new StringBuilder();
        builder.Append("version 1\n");

        if (mesh.HasBones)
        {
            builder.Append("nodes\n");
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

            var rootIndex = mesh.Bones.Parents.IndexOf(-1);
            if (rootIndex < 0)
            {
                throw new InvalidOperationException("-1 is not in list");
            }

            WriteBoneHierarchy(mesh, parentChild, rootIndex, -1, builder, 0);
            builder.Append("end\n");

            builder.Append("skeleton\n");
            builder.Append("time 0\n");
            for (var i = 0; i < mesh.Bones.Matrix.Count; i++)
            {
                var matrix = mesh.Bones.Matrix[i];
                var x = matrix[0, 3];
                var y = matrix[1, 3];
                var z = matrix[2, 3];
                builder.Append(i).Append(' ')
                    .Append(PyFloat.Fixed6(x)).Append(' ')
                    .Append(PyFloat.Fixed6(y)).Append(' ')
                    .Append(PyFloat.Fixed6(z)).Append(" 0.000000 0.000000 0.000000\n");
            }

            builder.Append("end\n");
        }
        else
        {
            builder.Append("nodes\n");
            builder.Append("0 \"root\" -1\n");
            builder.Append("end\n");

            builder.Append("skeleton\n");
            builder.Append("time 0\n");
            builder.Append("0 0.000000 0.000000 0.000000 0.000000 0.000000 0.000000\n");
            builder.Append("end\n");
        }

        builder.Append("triangles\n");
        for (var faceIndex = 0; faceIndex < mesh.Mesh.Face.Count; faceIndex++)
        {
            var face = mesh.Mesh.Face[faceIndex];
            builder.Append("material_").Append(faceIndex / 100).Append('\n');

            foreach (var vertexIndex in face)
            {
                var position = mesh.Mesh.Position[vertexIndex];
                var normal = mesh.Mesh.Normal[vertexIndex];
                var uv = mesh.Mesh.Uv[vertexIndex];

                var v = flipUv ? 1 - uv[1] : uv[1];

                int boneId;
                if (mesh.HasBones && vertexIndex < mesh.Bones.Joints.Count)
                {
                    var jointIndices = mesh.Bones.Joints[vertexIndex];
                    var weights = mesh.Bones.Weights[vertexIndex];
                    var maxWeight = weights.Max();
                    var maxWeightIndex = Array.IndexOf(weights, maxWeight);
                    boneId = jointIndices[maxWeightIndex];
                }
                else
                {
                    boneId = 0;
                }

                builder.Append(boneId).Append(' ')
                    .Append(PyFloat.Fixed6(position[0])).Append(' ')
                    .Append(PyFloat.Fixed6(position[1])).Append(' ')
                    .Append(PyFloat.Fixed6(position[2])).Append(' ')
                    .Append(PyFloat.Fixed6(normal[0])).Append(' ')
                    .Append(PyFloat.Fixed6(normal[1])).Append(' ')
                    .Append(PyFloat.Fixed6(normal[2])).Append(' ')
                    .Append(PyFloat.Fixed6(uv[0])).Append(' ')
                    .Append(PyFloat.Fixed6(v)).Append('\n');
            }
        }

        builder.Append("end\n");
        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    private static void WriteBoneHierarchy(
        MeshData mesh,
        Dictionary<int, List<int>> parentChild,
        int index,
        int parentIndex,
        StringBuilder builder,
        int depth)
    {
        if (depth > 1000)
        {
            throw new InvalidOperationException("maximum recursion depth exceeded");
        }

        builder.Append(index).Append(" \"").Append(mesh.Bones.Names[index]).Append("\" ")
            .Append(parentIndex).Append('\n');

        if (parentChild.TryGetValue(index, out var children))
        {
            foreach (var child in children)
            {
                WriteBoneHierarchy(mesh, parentChild, child, index, builder, depth + 1);
            }
        }
    }
}
