using System.Text;

namespace NeoXtractor.Core.Mesh;

/// <summary>ASCII mesh format converter (port of mesh_converter/formats/ascii.py).</summary>
public static class AsciiFormat
{
    public const string Name = "Text Mesh (ASCII) Format";

    public const string Extension = ".ascii";

    public static byte[] Convert(MeshData mesh, bool flipUv = false)
    {
        var builder = new StringBuilder();

        if (mesh.HasBones)
        {
            builder.Append(mesh.Bones.Names.Count).Append('\n');

            var boneCount = Math.Min(mesh.Bones.Names.Count, mesh.Bones.Parents.Count);
            for (var i = 0; i < boneCount; i++)
            {
                builder.Append(mesh.Bones.Names[i]).Append('\n');
                builder.Append(mesh.Bones.Parents[i]).Append('\n');
                if (mesh.Bones.Matrix.Count > 0 && i < mesh.Bones.Matrix.Count)
                {
                    var flat = mesh.Bones.Matrix[i].Flatten();
                    builder
                        .Append(PyFloat.Fixed6(flat[0])).Append(' ')
                        .Append(PyFloat.Fixed6(flat[1])).Append(' ')
                        .Append(PyFloat.Fixed6(flat[2])).Append(" 0 0 0 1\n");
                }
                else
                {
                    builder.Append("0.000000 0.000000 0.000000 0 0 0 1\n");
                }
            }
        }
        else
        {
            builder.Append("0\n");
        }

        builder.Append(mesh.Mesh.Position.Count).Append('\n');
        foreach (var position in mesh.Mesh.Position)
        {
            builder
                .Append(PyFloat.Fixed6(position[0])).Append(' ')
                .Append(PyFloat.Fixed6(position[1])).Append(' ')
                .Append(PyFloat.Fixed6(position[2])).Append('\n');
        }

        builder.Append(mesh.Mesh.Normal.Count).Append('\n');
        foreach (var normal in mesh.Mesh.Normal)
        {
            builder
                .Append(PyFloat.Fixed6(normal[0])).Append(' ')
                .Append(PyFloat.Fixed6(normal[1])).Append(' ')
                .Append(PyFloat.Fixed6(normal[2])).Append('\n');
        }

        if (mesh.HasUvs)
        {
            builder.Append(mesh.Mesh.Uv.Count).Append('\n');
            foreach (var uv in mesh.Mesh.Uv)
            {
                var v = flipUv ? 1 - uv[1] : uv[1];
                builder
                    .Append(PyFloat.Fixed6(uv[0])).Append(' ')
                    .Append(PyFloat.Fixed6(v)).Append('\n');
            }
        }
        else
        {
            builder.Append("0\n");
        }

        builder.Append(mesh.Mesh.Face.Count).Append('\n');
        foreach (var face in mesh.Mesh.Face)
        {
            builder.Append(face[0]).Append(' ').Append(face[1]).Append(' ').Append(face[2]).Append('\n');
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }
}
