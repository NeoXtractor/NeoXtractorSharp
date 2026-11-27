using System.Text;
using System.Text.Json;
using NeoXtractor.Core.Mesh;
using NeoXtractor.Core.Plugins;
using NeoXtractor.Plugin.EggyParty.Mesh;
using NeoXtractor.Plugin.EggyParty.Npk;

namespace NeoXtractor.Plugin.EggyParty;

internal sealed class EggyPartySelfTest : IGameSelfTest
{
    public string VectorsFileName => "eggyparty_vectors.json";

    public bool TryRun(string kind, JsonElement entry, out string actual)
    {
        actual = string.Empty;
        if (kind != "layout")
        {
            return false;
        }

        var input = Convert.FromHexString(entry.GetProperty("input").GetString()!);
        actual = LayoutActual(input, entry);
        return true;
    }

    public void RunSharedVectors(JsonElement root, Action<string, string, string> check)
    {
        if (root.TryGetProperty("eggyparty", out var vector) || root.TryGetProperty("eggparty", out vector))
        {
            var input = Convert.FromHexString(vector.GetProperty("input").GetString()!);
            var output = new byte[16];
            EggyPartyCipher.DecryptBlock(input, output, EggyPartyCipher.EggyPartyRoundKeys);
            check("eggyparty.decrypt_mode3_block", vector.GetProperty("output").GetString()!, Convert.ToHexString(output));
        }
    }

    private static string LayoutActual(byte[] input, JsonElement item)
    {
        var operation = item.GetProperty("op").GetString()!;
        var builder = new StringBuilder();
        switch (operation)
        {
            case "decode_positions":
            {
                var positions = EggyPartyLayout.DecodePositions(input, item.GetProperty("vertex_count").GetInt32());
                AppendDoubleMatrix(builder, positions);
                return builder.ToString();
            }

            case "decode_faces":
            {
                var faces = EggyPartyLayout.DecodeFaces(input, item.GetProperty("face_count").GetInt32());
                AppendIntMatrix(builder, faces);
                return builder.ToString();
            }

            case "decode_uv":
            {
                var uv = EggyPartyLayout.DecodeUv(input, item.GetProperty("count").GetInt32());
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
                var bits = EggyPartyLayout.UnpackRecords(input, vertexCount);
                var values = EggyPartyLayout.BitsToInt(bits, 64);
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

}
