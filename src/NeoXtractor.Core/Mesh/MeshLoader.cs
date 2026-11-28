using NeoXtractor.Core.Infrastructure;

namespace NeoXtractor.Core.Mesh;

/// <summary>Tries the caller's game-specific parser, then the shared NeoX parser.</summary>
public sealed class MeshLoader(IMeshParser? gameParser = null)
{
    private static readonly IMeshParser GenericParser = new MeshParser0();

    public IReadOnlyList<string> ParserInfo => gameParser is null
        ? [GenericParser.GetType().Name]
        : [gameParser.GetType().Name, GenericParser.GetType().Name];

    public MeshData? LoadFromBytes(byte[] data)
    {
        var mesh = (gameParser is null ? null : TryParse(gameParser, data)) ?? TryParse(GenericParser, data);
        if (mesh is null)
        {
            Log.Error("All selected mesh parsers failed");
        }

        return mesh;
    }

    private static MeshData? TryParse(IMeshParser parser, byte[] data)
    {
        var name = parser.GetType().Name;
        try
        {
            var mesh = parser.Parse(data);
            Log.Info($"Successfully parsed mesh data using {name}");
            return mesh;
        }
        catch (Exception exception)
        {
            Log.Debug($"{name} failed to parse mesh data from bytes: {exception.Message}");
            return null;
        }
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
