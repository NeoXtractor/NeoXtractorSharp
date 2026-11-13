using System.Text;

namespace NeoXtractor.Core.Mesh;

/// <summary>
/// Deterministic tagged JSON used by the mesh acceptance vectors. The Python
/// generator emits exactly this shape; see the comment at the top of
/// tests/mesh_vectors.json.
/// </summary>
public static class MeshCanonicalJson
{
    public static string Serialize(MeshData mesh)
    {
        var builder = new StringBuilder();
        builder.Append("{\"version\":").Append(mesh.Version)
            .Append(",\"type\":").Append(mesh.Type)
            .Append(",\"vertex_count\":").Append(mesh.VertexCount)
            .Append(",\"face_count\":").Append(mesh.FaceCount)
            .Append(",\"uv_count\":").Append(mesh.UvCount)
            .Append(",\"has_bones\":").Append(mesh.HasBones ? "true" : "false")
            .Append(",\"has_uvs\":").Append(mesh.HasUvs ? "true" : "false");

        builder.Append(",\"position\":");
        AppendVectors(builder, mesh.Mesh.Position);
        builder.Append(",\"normal\":");
        AppendVectors(builder, mesh.Mesh.Normal);
        builder.Append(",\"face\":");
        AppendIntVectors(builder, mesh.Mesh.Face);
        builder.Append(",\"uv\":");
        AppendVectors(builder, mesh.Mesh.Uv);

        builder.Append(",\"bones\":{\"has_bones\":").Append(mesh.Bones.HasBones)
            .Append(",\"count\":").Append(mesh.Bones.Count)
            .Append(",\"parents\":");
        PythonJson.AppendIntArray(builder, mesh.Bones.Parents);
        builder.Append(",\"names\":[");
        for (var i = 0; i < mesh.Bones.Names.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            PythonJson.AppendString(builder, mesh.Bones.Names[i]);
        }

        builder.Append(']');
        builder.Append(",\"matrix\":[");
        for (var i = 0; i < mesh.Bones.Matrix.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append('[');
            var flat = mesh.Bones.Matrix[i].Flatten();
            for (var k = 0; k < flat.Length; k++)
            {
                if (k > 0)
                {
                    builder.Append(',');
                }

                builder.Append(PyFloat.ReprJson(flat[k]));
            }

            builder.Append(']');
        }

        builder.Append(']');
        builder.Append(",\"joints\":");
        AppendIntVectors(builder, mesh.Bones.Joints);
        builder.Append(",\"weights\":");
        AppendVectors(builder, mesh.Bones.Weights);
        builder.Append("}}");
        return builder.ToString();
    }

    private static void AppendVectors(StringBuilder builder, List<double[]> values)
    {
        builder.Append('[');
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            PythonJson.AppendFloatArray(builder, values[i]);
        }

        builder.Append(']');
    }

    private static void AppendIntVectors(StringBuilder builder, List<int[]> values)
    {
        builder.Append('[');
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            PythonJson.AppendIntArray(builder, values[i]);
        }

        builder.Append(']');
    }
}
