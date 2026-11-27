namespace NeoXtractor.Core.Mesh;

/// <summary>Converts a game-specific mesh layout into the shared geometry model.</summary>
public interface IMeshParser
{
    MeshData Parse(byte[] data);
}
