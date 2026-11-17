using NeoXtractor.Core.Mesh;

namespace NeoXtractor.Core.Mesh.Formats;

/// <summary>A registered mesh output format.</summary>
public sealed record MeshFormat(string Key, string Name, string Extension, Func<MeshData, byte[]> Writer);

/// <summary>
/// Registry mirroring mesh_converter.FORMATS (same order and keys).
/// </summary>
public static class MeshConverter
{
    public static readonly IReadOnlyList<MeshFormat> Formats =
    [
        new("ascii", AsciiFormat.Name, AsciiFormat.Extension, mesh => AsciiFormat.Convert(mesh)),
        new("gltf", GltfFormat.Name, GltfFormat.Extension, mesh => GltfFormat.Convert(mesh)),
        new("iqe", IqeFormat.Name, IqeFormat.Extension, mesh => IqeFormat.Convert(mesh)),
        new("obj", ObjFormat.Name, ObjFormat.Extension, mesh => ObjFormat.Convert(mesh)),
        new("pmx", PmxFormat.Name, PmxFormat.Extension, mesh => PmxFormat.Convert(mesh)),
        new("smd", SmdFormat.Name, SmdFormat.Extension, mesh => SmdFormat.Convert(mesh)),
        new("fbx", FbxFormat.Name, FbxFormat.Extension, mesh => FbxFormat.Convert(mesh)),
    ];

    public static MeshFormat? Find(string format) =>
        Formats.FirstOrDefault(f => string.Equals(f.Key, format, StringComparison.OrdinalIgnoreCase));

    public static byte[] Convert(MeshData mesh, string format)
    {
        var spec = Find(format)
            ?? throw new ArgumentException($"Unknown mesh format: {format}");
        return spec.Writer(mesh);
    }
}
