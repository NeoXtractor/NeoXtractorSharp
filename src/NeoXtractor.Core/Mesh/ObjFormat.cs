using System.Text;

namespace NeoXtractor.Core.Mesh;

/// <summary>Wavefront OBJ converter, no skeleton (port of formats/obj.py).</summary>
public static class ObjFormat
{
    public const string Name = "Wavefront (OBJ) Format - No Skeleton";

    public const string Extension = ".obj";

    public static byte[] Convert(MeshData mesh, bool flipUv = false)
    {
        var builder = new StringBuilder();
        builder.Append("o Neox Mesh\n");

        foreach (var position in mesh.Mesh.Position)
        {
            builder.Append("v ")
                .Append(PyFloat.Repr(position[0])).Append(' ')
                .Append(PyFloat.Repr(position[1])).Append(' ')
                .Append(PyFloat.Repr(position[2])).Append('\n');
        }

        foreach (var normal in mesh.Mesh.Normal)
        {
            builder.Append("vn ")
                .Append(PyFloat.Repr(normal[0])).Append(' ')
                .Append(PyFloat.Repr(normal[1])).Append(' ')
                .Append(PyFloat.Repr(normal[2])).Append('\n');
        }

        foreach (var uv in mesh.Mesh.Uv)
        {
            var v = flipUv ? 1 - uv[1] : uv[1];
            builder.Append("vt ")
                .Append(PyFloat.Repr(uv[0])).Append(' ')
                .Append(PyFloat.Repr(v)).Append('\n');
        }

        foreach (var face in mesh.Mesh.Face)
        {
            if (mesh.HasUvs)
            {
                builder.Append("f ")
                    .Append(face[0] + 1).Append('/').Append(face[0] + 1).Append(' ')
                    .Append(face[1] + 1).Append('/').Append(face[1] + 1).Append(' ')
                    .Append(face[2] + 1).Append('/').Append(face[2] + 1).Append('\n');
            }
            else
            {
                builder.Append("f ")
                    .Append(face[0] + 1).Append(' ')
                    .Append(face[1] + 1).Append(' ')
                    .Append(face[2] + 1).Append('\n');
            }
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }
}
