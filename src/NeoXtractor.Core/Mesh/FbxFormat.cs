using System.Text;

namespace NeoXtractor.Core.Mesh;

/// <summary>FBX stub converter (port of formats/fbx.py, which only writes a header).</summary>
public static class FbxFormat
{
    public const string Name = "Autodesk (FBX) Format - Implementation Incomplete";

    public const string Extension = ".fbx";

    public static byte[] Convert(MeshData mesh) =>
        Encoding.Latin1.GetBytes("Kaydara FBX Binary  \0\u001a\0\u0085\u001c");
}
