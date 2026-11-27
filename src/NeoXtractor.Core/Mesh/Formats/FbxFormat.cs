using System.Buffers.Binary;
using System.Text;

using NeoXtractor.Core.Mesh;

namespace NeoXtractor.Core.Mesh.Formats;

/// <summary>
/// Autodesk FBX 7.4 binary converter (port of formats/fbx.py, which only wrote a
/// header). Emits a static mesh: positions, per-vertex normals, UVs and one
/// Phong material. Skeleton/skin clusters are not exported yet.
/// </summary>
public static class FbxFormat
{
    public const string Name = "Autodesk (FBX) Format - Static Mesh";

    public const string Extension = ".fbx";

    private const int FbxVersion = 7400;
    private const long GeometryId = 1000000;
    private const long ModelId = 2000000;
    private const long MaterialId = 3000000;
    private const long DocumentId = 100;

    private static ReadOnlySpan<byte> Header => "Kaydara FBX Binary  \0\u001a\0"u8;

    /// <summary>16-byte identifier that closes a binary FBX file.</summary>
    private static ReadOnlySpan<byte> FooterMagic =>
    [
        0xF8, 0x5A, 0x8C, 0x6A, 0xDE, 0xF5, 0xD9, 0x7E,
        0xEC, 0xE9, 0x0C, 0xE3, 0x75, 0x8F, 0x29, 0x0B,
    ];

    public static byte[] Convert(MeshData mesh)
    {
        var positions = mesh.Mesh.Position;
        var vertexCount = positions.Count;

        var vertices = new double[vertexCount * 3];
        for (var i = 0; i < vertexCount; i++)
        {
            var position = positions[i];
            vertices[i * 3] = position.Length > 0 ? position[0] : 0;
            vertices[i * 3 + 1] = position.Length > 1 ? position[1] : 0;
            vertices[i * 3 + 2] = position.Length > 2 ? position[2] : 0;
        }

        // FBX stores polygons as a flat index list where the last index of each
        // polygon is bitwise-negated. Triangles from the parser map 1:1.
        var polygonVertexIndex = new List<int>(mesh.Mesh.Face.Count * 3);
        foreach (var face in mesh.Mesh.Face)
        {
            if (face.Length < 3)
            {
                continue;
            }
            for (var corner = 0; corner < face.Length; corner++)
            {
                var index = face[corner];
                if (index < 0 || index >= vertexCount)
                {
                    polygonVertexIndex.Clear();
                    goto FacesBuilt;
                }
                polygonVertexIndex.Add(corner == face.Length - 1 ? ~index : index);
            }
        }

    FacesBuilt:

        var documents = new List<Node>
        {
            BuildHeaderExtension(),
            BuildGlobalSettings(),
            BuildDocuments(),
            new Node("References"),
            BuildDefinitions(),
            BuildObjects(mesh, vertices, polygonVertexIndex),
            BuildConnections(),
        };

        return Serialize(documents);
    }

    private static Node BuildHeaderExtension()
    {
        var now = DateTime.Now;
        var stamp = new Node("CreationTimeStamp")
            .Add(
                N("Version", 1000),
                N("Year", now.Year),
                N("Month", now.Month),
                N("Day", now.Day),
                N("Hour", now.Hour),
                N("Minute", now.Minute),
                N("Second", now.Second),
                N("Millisecond", now.Millisecond));

        return new Node("FBXHeaderExtension")
            .Add(
                N("FBXHeaderVersion", 1003),
                N("FBXVersion", FbxVersion),
                stamp,
                N("Creator", "NeoXtractor"));
    }

    private static Node BuildGlobalSettings() =>
        new Node("GlobalSettings")
            .Add(
                N("Version", 1000),
                new Node("Properties70")
                    .Add(
                        Property("UpAxis", "int", "Integer", 1),
                        Property("UpAxisSign", "int", "Integer", 1),
                        Property("FrontAxis", "int", "Integer", 2),
                        Property("FrontAxisSign", "int", "Integer", -1),
                        Property("CoordAxis", "int", "Integer", 0),
                        Property("CoordAxisSign", "int", "Integer", 1),
                        Property("OriginalUpAxis", "int", "Integer", 1),
                        Property("OriginalUpAxisSign", "int", "Integer", 1),
                        Property("UnitScaleFactor", "double", "Number", 1.0),
                        Property("OriginalUnitScaleFactor", "double", "Number", 1.0)));

    private static Node BuildDocuments() =>
        new Node("Documents")
            .Add(
                N("Count", 1),
                new Node("Document", DocumentId, string.Empty, "Scene")
                    .Add(
                        new Node("Properties70")
                            .Add(Property("SourceObject", "object", string.Empty, string.Empty)),
                        N("RootNode", 0L)));

    private static Node BuildDefinitions() =>
        new Node("Definitions")
            .Add(
                N("Version", 100),
                N("Count", 4),
                ObjectType("GlobalSettings", 1),
                ObjectType("Geometry", 1),
                ObjectType("Model", 1),
                ObjectType("Material", 1));

    private static Node ObjectType(string type, int count) =>
        new Node("ObjectType", type).Add(N("Count", count));

    private static Node BuildObjects(MeshData mesh, double[] vertices, List<int> polygonIndex)
    {
        var geometry = new Node("Geometry", GeometryId, ObjectName("NeoxMesh", "Geometry"), "Mesh")
            .Add(
                new Node("Properties70"),
                N("GeometryVersion", 124),
                N("Vertices", vertices),
                N("PolygonVertexIndex", polygonIndex.ToArray()));

        // Normals and UVs are per vertex in the parsed data; FBX can bind them
        // straight to vertices ("ByVertice"/"Direct"), which keeps the arrays
        // the same length as the position array.
        var layerElements = new List<(string Type, int Index)>();
        if (mesh.Mesh.Normal.Count == mesh.Mesh.Position.Count && mesh.Mesh.Normal.Count > 0)
        {
            var normals = new double[mesh.Mesh.Normal.Count * 3];
            for (var i = 0; i < mesh.Mesh.Normal.Count; i++)
            {
                var normal = mesh.Mesh.Normal[i];
                normals[i * 3] = normal.Length > 0 ? normal[0] : 0;
                normals[i * 3 + 1] = normal.Length > 1 ? normal[1] : 0;
                normals[i * 3 + 2] = normal.Length > 2 ? normal[2] : 0;
            }

            geometry.Add(new Node("LayerElementNormal", 0)
                .Add(
                    N("Version", 101),
                    N("Name", string.Empty),
                    N("MappingInformationType", "ByVertice"),
                    N("ReferenceInformationType", "Direct"),
                    N("Normals", normals)));
            layerElements.Add(("LayerElementNormal", 0));
        }

        if (mesh.HasUvs && mesh.Mesh.Uv.Count > 0)
        {
            var uvs = new double[mesh.Mesh.Uv.Count * 2];
            for (var i = 0; i < mesh.Mesh.Uv.Count; i++)
            {
                var uv = mesh.Mesh.Uv[i];
                uvs[i * 2] = uv.Length > 0 ? uv[0] : 0;
                uvs[i * 2 + 1] = uv.Length > 1 ? uv[1] : 0;
            }

            geometry.Add(new Node("LayerElementUV", 0)
                .Add(
                    N("Version", 101),
                    N("Name", "UVMap"),
                    N("MappingInformationType", "ByVertice"),
                    N("ReferenceInformationType", "Direct"),
                    N("UV", uvs)));
            layerElements.Add(("LayerElementUV", 0));
        }

        geometry.Add(new Node("LayerElementMaterial", 0)
            .Add(
                N("Version", 101),
                N("Name", string.Empty),
                N("MappingInformationType", "AllSame"),
                N("ReferenceInformationType", "IndexToDirect"),
                N("Materials", new[] { 0 })));
        layerElements.Add(("LayerElementMaterial", 0));

        var layer = new Node("Layer", 0).Add(N("Version", 100));
        foreach (var (type, index) in layerElements)
        {
            layer.Add(new Node("LayerElement")
                .Add(
                    N("Type", type),
                    N("TypedIndex", index)));
        }
        geometry.Add(layer);

        var model = new Node("Model", ModelId, ObjectName("NeoxMesh", "Model"), "Mesh")
            .Add(
                N("Version", 232),
                new Node("Properties70")
                    .Add(
                        Property("Lcl Translation", "Lcl Translation", string.Empty, 0.0, 0.0, 0.0),
                        Property("Lcl Rotation", "Lcl Rotation", string.Empty, 0.0, 0.0, 0.0),
                        Property("Lcl Scaling", "Lcl Scaling", string.Empty, 1.0, 1.0, 1.0),
                        Property("Visibility", "Visibility", string.Empty, 1.0)),
                N("Shading", true),
                N("Culling", "CullingOff"));

        var material = new Node("Material", MaterialId, ObjectName("NeoxMaterial", "Material"), string.Empty)
            .Add(
                N("Version", 102),
                N("ShadingModel", "phong"),
                N("MultiLayer", 0),
                new Node("Properties70")
                    .Add(
                        Property("AmbientColor", "Color", string.Empty, 0.2, 0.2, 0.2),
                        Property("DiffuseColor", "Color", string.Empty, 0.8, 0.8, 0.8),
                        Property("SpecularColor", "Color", string.Empty, 0.2, 0.2, 0.2),
                        Property("Shininess", "Number", string.Empty, 20.0),
                        Property("Opacity", "Number", string.Empty, 1.0)));

        return new Node("Objects").Add(geometry, model, material);
    }

    private static Node BuildConnections() =>
        new Node("Connections")
            .Add(
                new Node("C", "OO", GeometryId, ModelId),
                new Node("C", "OO", ModelId, 0L),
                new Node("C", "OO", MaterialId, ModelId));

    private static Node Property(string name, string type, string label, params object[] values)
    {
        var node = new Node("P").With(name, type, label, "A");
        foreach (var value in values)
        {
            node.With(value);
        }
        return node;
    }

    // Binary FBX separates the object name and class with bytes 00 01.
    private static string ObjectName(string name, string type) => name + "\0\u0001" + type;

    private static Node N(string name, params object[] properties) => new Node(name).With(properties);

    // ---- binary writer -----------------------------------------------------

    private sealed class Node
    {
        public Node(string name, params object[] properties)
        {
            Name = name;
            Properties.AddRange(properties);
        }

        public string Name { get; }

        public List<object> Properties { get; } = [];

        public List<Node> Children { get; } = [];

        public Node With(params object[] properties)
        {
            Properties.AddRange(properties);
            return this;
        }

        public Node Add(params Node[] children)
        {
            Children.AddRange(children);
            return this;
        }
    }

    private static byte[] Serialize(List<Node> document)
    {
        using var stream = new MemoryStream();
        stream.Write(Header);
        WriteI32(stream, FbxVersion);

        foreach (var node in document)
        {
            WriteNode(stream, node);
        }
        WriteNullRecord(stream);

        // Blender and Unity accept a missing footer, but the identifier keeps
        // stricter readers happy and is ignored by everyone else.
        stream.Write(new byte[25]);
        stream.Write(FooterMagic);
        stream.Write(new byte[4]);

        return stream.ToArray();
    }

    private static void WriteNode(Stream stream, Node node)
    {
        var start = stream.Position;
        WriteU32(stream, 0); // end offset, patched below
        WriteU32(stream, (uint)node.Properties.Count);

        var lengthPosition = stream.Position;
        WriteU32(stream, 0); // property list length, patched below

        var name = Encoding.UTF8.GetBytes(node.Name);
        stream.WriteByte((byte)name.Length);
        stream.Write(name);

        var propertiesStart = stream.Position;
        foreach (var property in node.Properties)
        {
            WriteProperty(stream, property);
        }
        PatchU32(stream, lengthPosition, (uint)(stream.Position - propertiesStart));

        foreach (var child in node.Children)
        {
            WriteNode(stream, child);
        }
        if (node.Children.Count > 0)
        {
            WriteNullRecord(stream);
        }

        PatchU32(stream, start, (uint)stream.Position);
    }

    private static void WriteProperty(Stream stream, object value)
    {
        switch (value)
        {
            case short number:
                stream.WriteByte((byte)'Y');
                WriteI16(stream, number);
                break;
            case int number:
                stream.WriteByte((byte)'I');
                WriteI32(stream, number);
                break;
            case long number:
                stream.WriteByte((byte)'L');
                WriteI64(stream, number);
                break;
            case bool flag:
                stream.WriteByte((byte)'C');
                stream.WriteByte(flag ? (byte)1 : (byte)0);
                break;
            case double number:
                stream.WriteByte((byte)'D');
                WriteF64(stream, number);
                break;
            case string text:
                stream.WriteByte((byte)'S');
                var bytes = Encoding.UTF8.GetBytes(text);
                WriteU32(stream, (uint)bytes.Length);
                stream.Write(bytes);
                break;
            case double[] values:
                stream.WriteByte((byte)'d');
                WriteU32(stream, (uint)values.Length);
                WriteU32(stream, 0); // encoding: raw
                WriteU32(stream, (uint)(values.Length * sizeof(double)));
                foreach (var item in values)
                {
                    WriteF64(stream, item);
                }
                break;
            case int[] values:
                stream.WriteByte((byte)'i');
                WriteU32(stream, (uint)values.Length);
                WriteU32(stream, 0);
                WriteU32(stream, (uint)(values.Length * sizeof(int)));
                foreach (var item in values)
                {
                    WriteI32(stream, item);
                }
                break;
            default:
                throw new NotSupportedException($"Unsupported FBX property type: {value.GetType()}");
        }
    }

    private static void WriteNullRecord(Stream stream)
    {
        Span<byte> zeros = stackalloc byte[13];
        stream.Write(zeros);
    }

    private static void PatchU32(Stream stream, long position, uint value)
    {
        var resume = stream.Position;
        stream.Position = position;
        WriteU32(stream, value);
        stream.Position = resume;
    }

    private static void WriteU32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteI32(Stream stream, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteI16(Stream stream, short value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteInt16LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteI64(Stream stream, long value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteF64(Stream stream, double value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, BitConverter.DoubleToInt64Bits(value));
        stream.Write(buffer);
    }
}
