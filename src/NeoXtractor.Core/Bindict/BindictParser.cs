namespace NeoXtractor.Core.Bindict;

/// <summary>Public entry points for reading and formatting NeoX binary dictionaries.</summary>
public sealed class BindictParser
{
    /// <summary>Reads a dictionary container or a standalone Bindict value.</summary>
    public object? Parse(byte[] data) => new BindictBinaryReader().Parse(data);

    /// <summary>Checks whether the buffer is a .pyc that carries bindict payloads.</summary>
    public bool IsBindictPyc(byte[] data) => BindictPyc.ContainsDictionary(data);

    /// <summary>Extracts every dictionary payload of a .pyc (or of a raw dictionary blob).</summary>
    public Dictionary<string, object?>? ExtractFromPyc(byte[] pycData) =>
        BindictPyc.Extract(pycData, BindictBinaryReader.ReadDictionary);

    /// <summary>Deterministic, tagged JSON encoding of a parsed tree (compact).</summary>
    public static string ToCanonicalJson(object? value) => ToCanonicalJson(value, pretty: false);

    /// <summary>Deterministic, tagged JSON encoding of a parsed tree.</summary>
    public static string ToCanonicalJson(object? value, bool pretty) => BindictCanonicalJson.Serialize(value, pretty);
}
