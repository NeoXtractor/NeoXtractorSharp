using System.Text;
using System.Text.Json;
using NeoXtractor.Core.Mesh;
using NeoXtractor.Core.Mesh.Formats;

namespace NeoXtractor.Cli;

/// <summary>CLI entry point for mesh parsing and conversion.</summary>
internal static class MeshCommand
{
    public static int Run(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("file", out var file) || string.IsNullOrWhiteSpace(file))
        {
            throw new ArgumentException("input mesh file path is required");
        }

        if (!File.Exists(file))
        {
            throw new ArgumentException($"input mesh file not found: {file}");
        }

        var mesh = new MeshLoader().LoadFromBytes(File.ReadAllBytes(file));
        if (mesh is null)
        {
            Console.Error.WriteLine($"error: failed to parse mesh file: {file}");
            return 1;
        }

        var wantsInfo = options.ContainsKey("info");
        var wantsConversion = options.TryGetValue("format", out var format);
        if (!wantsInfo && !wantsConversion)
        {
            wantsInfo = true;
        }

        if (wantsInfo)
        {
            PrintInfo(mesh);
        }

        if (wantsConversion)
        {
            if (string.IsNullOrWhiteSpace(format) || format == "true")
            {
                format = "gltf";
            }

            var spec = MeshConverter.Find(format)
                ?? throw new ArgumentException($"unknown mesh format: {format}");

            var output = options.GetValueOrDefault("out");
            if (string.IsNullOrWhiteSpace(output))
            {
                output = Path.ChangeExtension(file, spec.Extension);
            }
            else if (Directory.Exists(output))
            {
                output = Path.Combine(output, Path.GetFileName(Path.ChangeExtension(file, spec.Extension)));
            }

            var bytes = spec.Writer(mesh);
            File.WriteAllBytes(output, bytes);
            Console.WriteLine($"Wrote {output} ({bytes.Length} bytes, format={spec.Key})");
        }

        return 0;
    }

    public static void RunVectors(string testsDirectory, Action<string, string, string> check)
    {
        var path = Path.Combine(testsDirectory, "mesh_vectors.json");
        if (!File.Exists(path))
        {
            return;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (!document.RootElement.TryGetProperty("cases", out var cases))
        {
            return;
        }

        foreach (var item in cases.EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            var expected = item.GetProperty("expected").GetString()!;
            try
            {
                var kind = item.GetProperty("kind").GetString()!;
                var input = Convert.FromHexString(item.GetProperty("input").GetString()!);
                var actual = kind switch
                {
                    "parse" => ParseActual(input),
                    "convert" => ConvertActual(input, item.GetProperty("format").GetString()!),
                    "layout" => LayoutActual(input, item),
                    _ => throw new ArgumentException($"unknown vector kind: {kind}"),
                };
                check(name, expected, actual);
            }
            catch (Exception exception)
            {
                check(name, expected, $"EXCEPTION: {exception.Message}");
            }
        }
    }

    private static string ParseActual(byte[] input)
    {
        var mesh = new MeshLoader().LoadFromBytes(input);
        return mesh is null ? "null" : MeshCanonicalJson.Serialize(mesh);
    }

    private static string ConvertActual(byte[] input, string format)
    {
        var mesh = new MeshLoader().LoadFromBytes(input)
            ?? throw new InvalidOperationException("mesh parsing failed");
        return Convert.ToHexString(MeshConverter.Convert(mesh, format)).ToLowerInvariant();
    }

    private static string LayoutActual(byte[] input, JsonElement item)
    {
        var operation = item.GetProperty("op").GetString()!;
        var builder = new StringBuilder();
        switch (operation)
        {
            case "decode_positions":
            {
                var positions = EggPartyLayout.DecodePositions(input, item.GetProperty("vertex_count").GetInt32());
                AppendDoubleMatrix(builder, positions);
                return builder.ToString();
            }

            case "decode_faces":
            {
                var faces = EggPartyLayout.DecodeFaces(input, item.GetProperty("face_count").GetInt32());
                AppendIntMatrix(builder, faces);
                return builder.ToString();
            }

            case "decode_uv":
            {
                var uv = EggPartyLayout.DecodeUv(input, item.GetProperty("count").GetInt32());
                if (uv is null)
                {
                    return "null";
                }

                AppendDoubleMatrix(builder, uv);
                return builder.ToString();
            }

            case "bits_to_int":
            {
                var vertexCount = item.GetProperty("vertex_count").GetInt32();
                var bits = EggPartyLayout.UnpackRecords(input, vertexCount);
                var values = EggPartyLayout.BitsToInt(bits, 64);
                builder.Append('[');
                for (var i = 0; i < values.Length; i++)
                {
                    if (i > 0)
                    {
                        builder.Append(',');
                    }

                    builder.Append(values[i]);
                }

                builder.Append(']');
                return builder.ToString();
            }

            default:
                throw new ArgumentException($"unknown layout operation: {operation}");
        }
    }

    private static void AppendDoubleMatrix(StringBuilder builder, double[,] values)
    {
        builder.Append('[');
        for (var row = 0; row < values.GetLength(0); row++)
        {
            if (row > 0)
            {
                builder.Append(',');
            }

            builder.Append('[');
            for (var column = 0; column < values.GetLength(1); column++)
            {
                if (column > 0)
                {
                    builder.Append(',');
                }

                builder.Append(PyFloat.ReprJson(values[row, column]));
            }

            builder.Append(']');
        }

        builder.Append(']');
    }

    private static void AppendIntMatrix(StringBuilder builder, int[,] values)
    {
        builder.Append('[');
        for (var row = 0; row < values.GetLength(0); row++)
        {
            if (row > 0)
            {
                builder.Append(',');
            }

            builder.Append('[');
            for (var column = 0; column < values.GetLength(1); column++)
            {
                if (column > 0)
                {
                    builder.Append(',');
                }

                builder.Append(values[row, column]);
            }

            builder.Append(']');
        }

        builder.Append(']');
    }

    private static void PrintInfo(MeshData mesh)
    {
        Console.WriteLine($"version: {mesh.Version}");
        Console.WriteLine($"type: {mesh.Type}");
        Console.WriteLine($"vertices: {mesh.VertexCount}");
        Console.WriteLine($"faces: {mesh.FaceCount}");
        Console.WriteLine($"uvs: {mesh.UvCount}");
        Console.WriteLine($"bones: {mesh.Bones.Count}");

        if (mesh.Mesh.Position.Count == 0)
        {
            Console.WriteLine("bounds: (empty)");
            return;
        }

        var minX = mesh.Mesh.Position.Min(p => p[0]);
        var minY = mesh.Mesh.Position.Min(p => p[1]);
        var minZ = mesh.Mesh.Position.Min(p => p[2]);
        var maxX = mesh.Mesh.Position.Max(p => p[0]);
        var maxY = mesh.Mesh.Position.Max(p => p[1]);
        var maxZ = mesh.Mesh.Position.Max(p => p[2]);
        Console.WriteLine(
            $"bounds: ({PyFloat.Repr(minX)}, {PyFloat.Repr(minY)}, {PyFloat.Repr(minZ)}) - " +
            $"({PyFloat.Repr(maxX)}, {PyFloat.Repr(maxY)}, {PyFloat.Repr(maxZ)})");
    }
}
