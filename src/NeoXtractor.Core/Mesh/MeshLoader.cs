using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Mesh;

/// <summary>
/// Tries every known mesh parser (port of MeshLoader in mesh_loader/loader.py).
/// </summary>
public sealed class MeshLoader
{
    private static readonly (string Name, Func<byte[], MeshData> Parse)[] Parsers =
    [
        ("MeshParser0", new MeshParser0().Parse),
        ("Id5FloatMeshParser", new Id5FloatMeshParser().Parse),
        ("EggPartyMeshParser", new EggPartyMeshParser().Parse),
    ];

    public IReadOnlyList<string> ParserInfo => Parsers.Select(p => p.Name).ToArray();

    public MeshData? LoadFromBytes(byte[] data)
    {
        Log.Debug("Parsing mesh data from bytes");
        foreach (var (name, parse) in Parsers)
        {
            try
            {
                var mesh = parse(data);
                Log.Info($"Successfully parsed mesh data using {name}");
                return mesh;
            }
            catch (Exception exception)
            {
                Log.Warning($"{name} failed to parse mesh data from bytes: {exception.Message}");
            }
        }

        Log.Error("All byte-based mesh parsers failed");
        return null;
    }

    public MeshData? LoadFromFile(string path)
    {
        Log.Debug($"Loading mesh file: {path}");
        try
        {
            return LoadFromBytes(File.ReadAllBytes(path));
        }
        catch (Exception exception)
        {
            Log.Error($"Failed to read mesh file: {exception.Message}");
            return null;
        }
    }
}
