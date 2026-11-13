using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeoXtractor.Core;
using NeoXtractor.Core.Archives;
using NeoXtractor.Core.Audio.Wwise;
using NeoXtractor.Core.Hashing;
using NeoXtractor.Core.Id5Mapping;
using NeoXtractor.Core.Id5Mapping.Tools;
using NeoXtractor.Core.Id5Mapping.Wwise;
using NeoXtractor.Core.Images;
using NeoXtractor.Core.Infrastructure;
using NeoXtractor.Core.Npk;
using NeoXtractor.Core.Video.NewBasis;
using NeoXtractor.Core.Wpk;
using NeoXtractor.Core.XmlConverter;

namespace NeoXtractor.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        var command = args[0];
        var options = ParseOptions(args[1..]);

        if (options.TryGetValue("log-level", out var level) && Enum.TryParse<LogLevel>(level, true, out var parsed))
        {
            Log.MinimumLevel = parsed;
        }
        else if (Environment.GetEnvironmentVariable("LOG_LEVEL") is { } envLevel
                 && Enum.TryParse<LogLevel>(envLevel, true, out var envParsed))
        {
            Log.MinimumLevel = envParsed;
        }

        try
        {
            return command switch
            {
                "list" => List(options),
                "extract" => Extract(options),
                "image" => ConvertImage(options),
                "audio" => ConvertAudio(options),
                "nbs" => ConvertNbs(options),
                "bindict" => BindictCommand.Run(options),
                "mesh" => MeshCommand.Run(options),
                "pathindex" => PathIndexCommand.Run(options),
                "wwiseindex" => WwiseIndexCommand.Run(options),
                "info" => Info(options),
                "selftest" => SelfTest(options),
                "--version" or "version" => PrintVersion(),
                _ => Unknown(command),
            };
        }
        catch (Exception exc)
        {
            Console.Error.WriteLine($"error: {exc.Message}");
            if (Log.MinimumLevel <= LogLevel.Debug)
            {
                Console.Error.WriteLine(exc);
            }
            return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            NeoXtractor CLI (.NET 11) - extract resources from NeoX NPK archives

            Usage:
              neoxtractor-cli info     <npk> [--config <json>]
              neoxtractor-cli list     <npk> [--config <json>] [--filter <glob>]
              neoxtractor-cli extract  <npk> [-o <dir>] [--config <json>] [--filter <glob>] [--raw]
              neoxtractor-cli image    <texture|archive> [-o <png>] [--ext <ext>|--entry <id|name>]
              neoxtractor-cli audio    <wem|bnk> [-o <out>] [--target ogg|opus|wav] [--list]
              neoxtractor-cli nbs      <nbs> [-o <ivf|mkv>] [--to ivf|mkv|info]
              neoxtractor-cli bindict  <pyc> [-o <txt>] [--json]
              neoxtractor-cli mesh     <mesh> [-o <out>] [--format gltf|obj|smd|ascii|iqe|pmx|fbx] [--info]
              neoxtractor-cli pathindex build <dir> [-o <bin>]
              neoxtractor-cli pathindex tojson <bin> [-o <json>]
              neoxtractor-cli pathindex fromjson <json> [-o <bin>]
              neoxtractor-cli wwiseindex convert <input> [-o <output>]
              neoxtractor-cli wwiseindex info <bin>
              neoxtractor-cli wwiseindex build <events.py|json> [-o <bin>]
              neoxtractor-cli selftest [--vectors <vectors.json>]
              neoxtractor-cli --version

            Options:
              --config <json>     Game config JSON (XOR/AES keys, name map)
              --xor-key <uint>    Override BASIC_XOR decryption key
              --info-size <int>   Override index entry size (28 or 32)
              --filter <glob>     Filter entries by filename (e.g. *.png)
              -o, --out <path>    Output directory for extract / output path for image/audio/nbs
              --ext <ext>         Override texture extension for the image command
              --entry <id|name>   Convert one archive entry instead of a raw texture file
              --target <t>        Force audio target (ogg/opus/wav); default: probe decides
              --list              List embedded bank media instead of extracting
              --raw               Export original source bytes instead of decoded data
              --merge-counterpart Overlay the base/hot-update counterpart IDX (WPK only)
              --restore-paths     Restore original vfs paths from THFB + path_index.bin (WPK only)
              --log-level <level> Debug|Info|Warning|Error|Critical

            Supported containers: NXPK, EXPK, SKPW IDX + WPK, standalone FKPW WPK
            """);
    }

    private static int PrintVersion()
    {
        Console.WriteLine($"NeoXtractor {BuildInfo.Version ?? "development"} (Build: {BuildInfo.ShortCommitHash})");
        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"Unknown command: {command}");
        PrintUsage();
        return 2;
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var positional = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                var key = arg[2..];
                if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                {
                    options[key] = args[++i];
                }
                else
                {
                    options[key] = "true";
                }
            }
            else if (arg is "-o" or "-O")
            {
                options["out"] = i + 1 < args.Length ? args[++i] : string.Empty;
            }
            else
            {
                positional.Add(arg);
            }
        }

        if (positional.Count > 0)
        {
            options["file"] = positional[0];
        }
        for (var i = 1; i < positional.Count; i++)
        {
            options[$"arg{i}"] = positional[i];
        }
        return options;
    }

    private static NpkReadOptions BuildReadOptions(Dictionary<string, string> options)
    {
        var readOptions = new NpkReadOptions();

        if (options.TryGetValue("config", out var configPath))
        {
            var config = GameConfig.FromFile(configPath);
            if (config.ReadOptions is not null)
            {
                readOptions = config.ReadOptions with { };
            }
        }

        if (options.TryGetValue("xor-key", out var xorKey) && uint.TryParse(xorKey, out var key))
        {
            readOptions = readOptions with { DecryptionKey = key };
        }
        if (options.TryGetValue("info-size", out var infoSize) && int.TryParse(infoSize, out var size))
        {
            readOptions = readOptions with { InfoSize = size };
        }
        return readOptions;
    }

    private static string RequireFile(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("file", out var file) || !File.Exists(file))
        {
            throw new ArgumentException("A valid NPK file path is required.");
        }
        return file;
    }

    private static bool Matches(string filename, string? filter)
    {
        if (string.IsNullOrEmpty(filter))
        {
            return true;
        }
        // Simple glob: supports '*' and '?' over the whole filename.
        var pattern = "^" + System.Text.RegularExpressions.Regex.Escape(filter)
            .Replace("\\*", ".*", StringComparison.Ordinal)
            .Replace("\\?", ".", StringComparison.Ordinal) + "$";
        return System.Text.RegularExpressions.Regex.IsMatch(filename, pattern,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private static IArchiveReader Open(Dictionary<string, string> options)
    {
        return ArchiveFactory.Open(RequireFile(options), BuildReadOptions(options), new WpkOpenOptions
        {
            MergeCounterpart = options.ContainsKey("merge-counterpart"),
            RestorePaths = options.ContainsKey("restore-paths"),
        });
    }

    /// <summary>Convert a compressed texture (or one archive entry) to PNG via the kernel.</summary>
    private static int ConvertImage(Dictionary<string, string> options)
    {
        var file = RequireFile(options);
        byte[] data;
        string extension;

        if (options.TryGetValue("entry", out var entrySpec))
        {
            using var archive = ArchiveFactory.Open(file, BuildReadOptions(options), new WpkOpenOptions
            {
                MergeCounterpart = options.ContainsKey("merge-counterpart"),
                RestorePaths = options.ContainsKey("restore-paths"),
            });

            NpkEntry? entry = null;
            if (int.TryParse(entrySpec, out var entryId))
            {
                entry = archive.LoadEntry(entryId);
            }
            else
            {
                for (var i = 0; i < archive.Indices.Count; i++)
                {
                    if (!archive.Indices[i].Filename.Contains(entrySpec, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    entry = archive.LoadEntry(i);
                    break;
                }
            }
            if (entry is null)
            {
                throw new ArgumentException($"Entry not found: {entrySpec}");
            }
            data = entry.Data;
            extension = entry.Extension;
        }
        else
        {
            data = File.ReadAllBytes(file);
            extension = options.GetValueOrDefault("ext") ?? Path.GetExtension(file).TrimStart('.');
        }

        var image = TextureConverter.Convert(data, extension);
        var output = options.GetValueOrDefault("out") ?? Path.ChangeExtension(file, ".png");
        File.WriteAllBytes(output, image.ToPngBytes());
        Console.WriteLine($"{image.Width}x{image.Height} RGBA -> {output}");
        return 0;
    }

    /// <summary>Convert a WEM, or list/extract the WEM media of a BNK bank.</summary>
    private static int ConvertAudio(Dictionary<string, string> options)
    {
        var file = RequireFile(options);
        var data = File.ReadAllBytes(file);

        if (data.AsSpan(0, 4).SequenceEqual("BKHD"u8) || options.ContainsKey("bank"))
        {
            var bank = new BnkContainer.Bnk(data);
            if (options.ContainsKey("list"))
            {
                foreach (var id in bank.ListFiles())
                {
                    Console.WriteLine(id);
                }
                return 0;
            }

            var directory = options.GetValueOrDefault("out") ?? (file + "_bank");
            var exported = 0;
            foreach (var entry in bank.Files)
            {
                var path = Path.Combine(directory, $"{entry.FileId}.wem");
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(path, entry.Content);
                exported++;
            }
            Console.WriteLine($"Done: {exported} media extracted -> {directory}");
            return 0;
        }

        var target = options.GetValueOrDefault("target");
        if (target is null)
        {
            target = Wem.Probe(data).Codec switch
            {
                "opus" => "opus",
                "pcm" => "wav",
                _ => "ogg",
            };
        }

        var output = options.GetValueOrDefault("out")
                     ?? Path.ChangeExtension(file, target == "opus" ? ".opus" : $".{target}");
        var result = Wem.Convert(data, target);
        File.WriteAllBytes(output, result);
        Console.WriteLine($"{data.Length} bytes -> {result.Length} bytes -> {output}");
        return 0;
    }

    /// <summary>Parse a NewBasis .nbs file and export IVF/MKV or print stream info.</summary>
    private static int ConvertNbs(Dictionary<string, string> options)
    {
        var file = RequireFile(options);
        var data = File.ReadAllBytes(file);
        var video = Nbs.Parse(data);

        var mode = options.GetValueOrDefault("to") ?? "mkv";
        switch (mode)
        {
            case "info":
                Console.WriteLine($"Size:     {video.Width}x{video.Height}");
                Console.WriteLine($"FPS:      {video.Fps}");
                Console.WriteLine($"Frames:   {video.FrameCount}");
                Console.WriteLine($"Duration: {video.DurationMs} ms");
                if (video.Audio is { } audio)
                {
                    Console.WriteLine($"Audio:    mp3 {audio.Channels}ch {audio.SampleRate} Hz " +
                                      $"({audio.Seconds:F2}s, {audio.Mp3.Length} bytes)");
                }
                foreach (var warning in video.Warnings)
                {
                    Console.WriteLine($"Warning:  {warning}");
                }
                return 0;
            case "ivf":
            {
                var output = options.GetValueOrDefault("out") ?? Path.ChangeExtension(file, ".ivf");
                File.WriteAllBytes(output, Nbs.ToIvf(video));
                Console.WriteLine($"{video.FrameCount} frames -> {output}");
                return 0;
            }
            default:
            {
                var output = options.GetValueOrDefault("out") ?? Path.ChangeExtension(file, ".mkv");
                File.WriteAllBytes(output, Nbs.ToMkv(video));
                Console.WriteLine($"{video.FrameCount} frames -> {output}");
                return 0;
            }
        }
    }

    private static int Info(Dictionary<string, string> options)
    {
        using var archive = Open(options);
        Console.WriteLine($"File:        {archive.FilePath}");
        Console.WriteLine($"Type:        {archive.ArchiveType}");
        Console.WriteLine($"Entries:     {archive.FileCount}");
        if (archive is NpkFile npk)
        {
            Console.WriteLine($"Var1:        {npk.Var1}");
            Console.WriteLine($"EncryptMode: {npk.EncryptMode}");
            Console.WriteLine($"HashMode:    {npk.HashMode}");
            Console.WriteLine($"IndexOffset: 0x{npk.IndexOffset:X}");
            Console.WriteLine($"InfoSize:    {npk.InfoSize}");
        }
        else if (archive is IdxWpkFile wpk)
        {
            Console.WriteLine($"Mode:        {wpk.Mode}");
            Console.WriteLine($"BaseDir:     {wpk.BaseDir}");
            Console.WriteLine($"Counterpart: {wpk.CounterpartIdxPath ?? "none"}");
        }
        return 0;
    }

    private static int List(Dictionary<string, string> options)
    {
        using var npk = Open(options);
        var filter = options.GetValueOrDefault("filter");
        Console.WriteLine($"{"ID",-8}{"Name",-56}{"Offset",-14}{"Length",-12}{"OrigLen",-12}{"Compression",-12}Encryption");
        foreach (var (index, i) in npk.Indices.Select((index, i) => (index, i)))
        {
            if (!Matches(index.Filename, filter))
            {
                continue;
            }
            Console.WriteLine(
                $"{i,-8}{Trim(index.Filename, 54),-56}{"0x" + index.FileOffset.ToString("X8"),-14}" +
                $"{index.FileLength,-12}{index.FileOriginalLength,-12}{index.ZipFlag,-12}{index.EncryptFlag}");
        }
        return 0;
    }

    private static string Trim(string value, int max) =>
        value.Length <= max ? value : value[..(max - 3)] + "...";

    private static int Extract(Dictionary<string, string> options)
    {
        var file = RequireFile(options);
        var readOptions = BuildReadOptions(options);
        var decoded = !options.ContainsKey("raw");
        var filter = options.GetValueOrDefault("filter");
        var outputDir = options.GetValueOrDefault("out")
                        ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!,
                            Path.GetFileNameWithoutExtension(file) + "_extracted");
        Directory.CreateDirectory(outputDir);

        using var npk = ArchiveFactory.Open(file, readOptions, new WpkOpenOptions
        {
            MergeCounterpart = options.ContainsKey("merge-counterpart"),
            RestorePaths = options.ContainsKey("restore-paths"),
        });
        var exported = 0;
        var failed = 0;

        for (var i = 0; i < npk.Indices.Count; i++)
        {
            var index = npk.Indices[i];
            if (!Matches(index.Filename, filter))
            {
                continue;
            }

            try
            {
                var entry = npk.LoadEntry(i);

                var name = SanitizeRelativePath(entry.GetExportFilename(decoded));
                var target = Path.Combine(outputDir, name);
                entry.SaveToFile(target, decoded);
                exported++;
                if (exported % 100 == 0)
                {
                    Console.WriteLine($"[{exported}/{npk.FileCount}] extracted...");
                }
            }
            catch (Exception exc)
            {
                failed++;
                Console.Error.WriteLine($"entry {i} ({index.Filename}): {exc.Message}");
            }
        }

        Console.WriteLine($"Done: {exported} extracted, {failed} failed -> {outputDir}");
        return failed > 0 ? 1 : 0;
    }

    private static string SanitizeRelativePath(string name)
    {
        var parts = name.Split('/', '\\');
        var safe = parts.Select(part =>
        {
            var cleaned = string.Concat(part.Select(c =>
                Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            return cleaned is "" or "." or ".." ? "_" : cleaned;
        });
        return Path.Combine(safe.ToArray());
    }

    /// <summary>
    /// Verifies the C# port against reference vectors generated from the Python core.
    /// </summary>
    private static int SelfTest(Dictionary<string, string> options)
    {
        var vectorsPath = options.GetValueOrDefault("vectors")
                          ?? FindVectorsFile();
        if (vectorsPath is null || !File.Exists(vectorsPath))
        {
            Console.Error.WriteLine("vectors.json not found; pass --vectors <path>");
            return 2;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(vectorsPath));
        var root = doc.RootElement;
        var passed = 0;
        var failed = 0;
        var textureFailures = new List<(string Name, string Expected, string Actual)>();

        void Check(string name, string expected, string actual)
        {
            if (string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                passed++;
            }
            else
            {
                failed++;
                if (name.StartsWith("texture.", StringComparison.Ordinal))
                {
                    textureFailures.Add((name, expected, actual));
                }
                if (expected.Length > 96 && actual.Length == expected.Length)
                {
                    // Compact diff for byte buffers: report how many bytes differ,
                    // which channels, and the first few differing positions.
                    var diffBytes = 0;
                    var min = byte.MaxValue;
                    var max = 0;
                    var channels = new int[4];
                    var first = new List<string>();
                    for (var i = 0; i < expected.Length / 2; i++)
                    {
                        var e = Convert.FromHexString(expected.Substring(i * 2, 2))[0];
                        var a = Convert.FromHexString(actual.Substring(i * 2, 2))[0];
                        if (e == a)
                        {
                            continue;
                        }
                        diffBytes++;
                        channels[i % 4]++;
                        var delta = Math.Abs(e - a);
                        min = Math.Min(min, (byte)delta);
                        max = Math.Max(max, delta);
                        if (first.Count < 4)
                        {
                            first.Add($"@{i}(ch{i % 4}) {e:X2}->{a:X2}");
                        }
                    }
                    Console.Error.WriteLine(
                        $"FAIL {name}: {diffBytes}/{expected.Length / 2} bytes differ " +
                        $"channels(R,G,B,A)={string.Join(",", channels)} delta={min}..{max} {string.Join(" ", first)}");
                }
                else
                {
                    Console.Error.WriteLine($"FAIL {name}\n  expected: {expected}\n  actual:   {actual}");
                }
            }
        }

        foreach (var item in root.GetProperty("mesh_hash").EnumerateArray())
        {
            var text = item.GetProperty("text").GetString()!;
            var expected = item.GetProperty("hash").GetUInt32();
            Check($"mesh_hash('{text}')", expected.ToString(), NpkHashV1.MeshHash(text).ToString());
        }

        var rotor = root.GetProperty("rotor");
        var rotorKey = rotor.GetProperty("key").GetString()!;
        var plaintext = Convert.FromHexString(rotor.GetProperty("plaintext").GetString()!);
        var rotorInstance = new Rotor(rotorKey);
        var cipher = rotorInstance.Encrypt(plaintext);
        Check("rotor.encrypt", rotor.GetProperty("ciphertext").GetString()!, Convert.ToHexString(cipher));
        Check("rotor.decrypt", rotor.GetProperty("decrypted").GetString()!,
            Convert.ToHexString(new Rotor(rotorKey).Decrypt(cipher)));

        var rc4 = root.GetProperty("rc4");
        var rc4Key = System.Text.Encoding.UTF8.GetBytes(rc4.GetProperty("key").GetString()!);
        var rc4Plain = Convert.FromHexString(rc4.GetProperty("plaintext").GetString()!);
        Check("arc4", rc4.GetProperty("ciphertext").GetString()!,
            Convert.ToHexString(new Arc4(rc4Key).Decrypt(rc4Plain)));

        var expk = root.GetProperty("expk");
        var expkInput = Convert.FromHexString(expk.GetProperty("input").GetString()!);
        Check("expk.decrypt", expk.GetProperty("output").GetString()!,
            Convert.ToHexString(new ExpkKeyGenerator().Decrypt(expkInput)));

        var egg = root.GetProperty("eggparty");
        var eggInput = Convert.FromHexString(egg.GetProperty("input").GetString()!);
        var roundKeys = EggPartyTestKeys();
        Check("eggparty.decrypt_mode3_block", egg.GetProperty("output").GetString()!,
            Convert.ToHexString(EggParty.DecryptMode3Block(eggInput, roundKeys)));

        foreach (var item in root.GetProperty("xor").EnumerateArray())
        {
            var entry = new NpkEntry
            {
                EncryptFlag = new DecryptionType(item.GetProperty("flag").GetUInt16()),
                FileLength = item.GetProperty("file_length").GetUInt32(),
                FileOriginalLength = item.GetProperty("file_original_length").GetUInt32(),
                Crc = item.GetProperty("crc").GetUInt32(),
                Data = Convert.FromHexString(item.GetProperty("input").GetString()!),
            };
            var expected = item.GetProperty("output").GetString()!;
            var actual = Convert.ToHexString(Decryption.DecryptEntry(entry, item.GetProperty("key").GetUInt32()));
            Check($"xor.decrypt(flag={entry.EncryptFlag.Value}, len={entry.FileLength})", expected, actual);
        }

        foreach (var item in root.GetProperty("detection").EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            var data = Convert.FromHexString(item.GetProperty("data").GetString()!);
            Check($"detection.is_binary({name})",
                item.GetProperty("binary").GetBoolean().ToString(),
                Detection.IsBinary(data).ToString());
            if (data.Length > 0)
            {
                var textExt = item.GetProperty("text_ext").GetString();
                var binaryExt = item.GetProperty("binary_ext").GetString();
                var expectedExt = textExt ?? binaryExt ?? "dat";
                var flags = textExt is not null ? NpkEntryDataFlags.Text : NpkEntryDataFlags.None;
                Check($"detection.get_ext({name})", expectedExt, Detection.GetExt(data, flags));
            }
            Check($"detection.get_file_category({name})",
                item.GetProperty("category").GetString()!,
                Detection.GetFileCategory(item.GetProperty("binary_ext").GetString()
                    ?? item.GetProperty("text_ext").GetString() ?? "dat"));
        }

        if (root.TryGetProperty("npk_decompression", out var npkDec))
        {
            Check("decompression.strip_none_wrapper", npkDec.GetProperty("strip_none").GetString()!,
                Convert.ToHexString(Decompression.StripNoneWrapper(
                    Convert.FromHexString(npkDec.GetProperty("strip_none_input").GetString()!))).ToLowerInvariant());

            Check("decompression.unpack_lz4_like", npkDec.GetProperty("lz4_like").GetString()!,
                Convert.ToHexString(Decompression.UnpackLz4Like(
                    Convert.FromHexString(npkDec.GetProperty("lz4_like_input").GetString()!))).ToLowerInvariant());

            Check("decompression.unpack_stzb", npkDec.GetProperty("stzb").GetString()!,
                Convert.ToHexString(Decompression.UnpackStzb(
                    Convert.FromHexString(npkDec.GetProperty("stzb_input").GetString()!))).ToLowerInvariant());

            Check("decompression.unpack_rotor", npkDec.GetProperty("rotor_output").GetString()!,
                Convert.ToHexString(Decompression.UnpackRotor(
                    Convert.FromHexString(npkDec.GetProperty("rotor_input").GetString()!))).ToLowerInvariant());
        }

        if (root.TryGetProperty("wpk_derive_key", out var deriveKeys))
        {
            foreach (var item in deriveKeys.EnumerateArray())
            {
                var length = item.GetProperty("length").GetUInt64();
                var t = (byte)item.GetProperty("t").GetUInt32();
                Check($"wpk.derive_key({length},{t})", item.GetProperty("key").GetString()!,
                    Convert.ToHexString(WpkDecryption.DeriveKey(length, t)).ToLowerInvariant());
            }
        }

        if (root.TryGetProperty("wpk_stage1", out var stage1))
        {
            foreach (var item in stage1.EnumerateArray())
            {
                var payload = Convert.FromHexString(item.GetProperty("payload").GetString()!);
                var skip = item.GetProperty("skip_header").GetBoolean();
                var result = WpkDecryption.DecodePayloadStage1(payload, skip);
                Check($"wpk.stage1({item.GetProperty("tag").GetString()},p={item.GetProperty("p").GetInt32()},skip={skip})",
                    item.GetProperty("output").GetString()!,
                    result is null ? "" : Convert.ToHexString(result.Value.Body).ToLowerInvariant());
                if (result is not null)
                {
                    Check($"wpk.stage1.tag({skip})", item.GetProperty("decoded_tag").GetUInt32().ToString(),
                        result.Value.Tag.ToString());
                }
            }
        }

        if (root.TryGetProperty("wpk_header_decode", out var hdr))
        {
            var buffer = Convert.FromHexString(hdr.GetProperty("input").GetString()!);
            WpkDecryption.HeaderDecode(buffer);
            Check("wpk.header_decode", hdr.GetProperty("output").GetString()!,
                Convert.ToHexString(buffer).ToLowerInvariant());
        }

        if (root.TryGetProperty("wpk_xor", out var xorVec))
        {
            var buffer = Convert.FromHexString(xorVec.GetProperty("input").GetString()!);
            WpkDecryption.XorLinear(buffer, 20, 0x1F);
            WpkDecryption.XorOffset(buffer, 20, 10, 0x1F);
            Check("wpk.xor_linear+xor_offset", xorVec.GetProperty("output").GetString()!,
                Convert.ToHexString(buffer).ToLowerInvariant());
        }

        if (root.TryGetProperty("idx_record", out var idxRecords))
        {
            foreach (var item in idxRecords.EnumerateArray())
            {
                var (rawHash, pkgId, offset, payloadSize, hdrSize) = IdxReader.ParseIdxRecord(
                    Convert.FromHexString(item.GetProperty("record").GetString()!),
                    item.GetProperty("size").GetInt32());
                Check($"wpk.idx_record.hash({item.GetProperty("size").GetInt32()})",
                    item.GetProperty("hash").GetString()!, Convert.ToHexString(rawHash).ToLowerInvariant());
                Check($"wpk.idx_record.pkg({item.GetProperty("size").GetInt32()})",
                    item.GetProperty("pkg_id").GetUInt32().ToString(), pkgId.ToString());
                Check($"wpk.idx_record.offset({item.GetProperty("size").GetInt32()})",
                    item.GetProperty("offset").GetUInt32().ToString(), offset.ToString());
                Check($"wpk.idx_record.payload({item.GetProperty("size").GetInt32()})",
                    item.GetProperty("payload_size").GetUInt32().ToString(), payloadSize.ToString());
                Check($"wpk.idx_record.hdr({item.GetProperty("size").GetInt32()})",
                    item.GetProperty("hdr_size").GetUInt32().ToString(), hdrSize.ToString());
            }
        }

        if (root.TryGetProperty("payload_window", out var windows))
        {
            foreach (var item in windows.EnumerateArray())
            {
                var data = Convert.FromHexString(item.GetProperty("data").GetString()!);
                var window = WpkPayloadWindow.Resolve(
                    (absOff, length) => absOff + length <= data.Length ? data[(int)absOff..(int)(absOff + length)] : [],
                    0, item.GetProperty("payload_size").GetUInt32(), item.GetProperty("hdr_size").GetUInt32());
                Check($"wpk.payload_window.output({item.GetProperty("kind").GetString()})",
                    item.GetProperty("output").GetString()!, Convert.ToHexString(window.Payload).ToLowerInvariant());
                Check($"wpk.payload_window.source({item.GetProperty("kind").GetString()})",
                    item.GetProperty("source").GetString()!, window.Source);
                Check($"wpk.payload_window.hdr({item.GetProperty("kind").GetString()})",
                    item.GetProperty("out_hdr").GetUInt32().ToString(), window.HdrSize.ToString());
            }
        }

        if (root.TryGetProperty("cobl", out var cobl))
        {
            var (patched, probeLen) = new WpkPayloadProcessor().DeobfuscateCoblProbeRegion(
                Convert.FromHexString(cobl.GetProperty("input").GetString()!));
            Check("wpk.cobl_probe.output", cobl.GetProperty("output").GetString()!,
                Convert.ToHexString(patched).ToLowerInvariant());
            Check("wpk.cobl_probe.len", cobl.GetProperty("probe_len").GetInt32().ToString(), probeLen.ToString());
        }

        if (root.TryGetProperty("slot_score", out var scores))
        {
            var processor = new WpkPayloadProcessor();
            foreach (var item in scores.EnumerateArray())
            {
                var (score, _) = processor.ScoreSlotStage1Candidate(
                    Convert.FromHexString(item.GetProperty("data").GetString()!));
                Check($"wpk.slot_score({item.GetProperty("name").GetString()})",
                    item.GetProperty("score").GetInt32().ToString(), score.ToString());
            }
        }

        if (root.TryGetProperty("xxh32", out var hashes))
        {
            foreach (var item in hashes.EnumerateArray())
            {
                var data = Convert.FromHexString(item.GetProperty("data").GetString()!);
                Check($"xxh32(seed={item.GetProperty("seed").GetUInt32()})",
                    item.GetProperty("hash").GetUInt32().ToString(),
                    PathHashIndex.Xxh32(data, item.GetProperty("seed").GetUInt32()).ToString());
            }
        }

        // Texture vectors live next to the algorithm vectors and are optional.
        var texturePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(vectorsPath))!, "texture_vectors.json");
        if (File.Exists(texturePath))
        {
            using var textureDoc = JsonDocument.Parse(File.ReadAllText(texturePath));
            var textureRoot = textureDoc.RootElement;
            if (textureRoot.TryGetProperty("formats", out var formats))
            {
                foreach (var item in formats.EnumerateArray())
                {
                    var fmt = item.GetProperty("format").GetString()!;
                    var width = item.GetProperty("width").GetInt32();
                    var height = item.GetProperty("height").GetInt32();
                    var bx = item.GetProperty("block_x").GetInt32();
                    var by = item.GetProperty("block_y").GetInt32();
                    var data = Convert.FromHexString(item.GetProperty("data").GetString()!);
                    try
                    {
                        var image = TextureConverter.DecodeFormat(fmt, data, width, height, bx, by);
                        Check($"texture.format({fmt},{bx}x{by})",
                            item.GetProperty("rgba").GetString()!,
                            Convert.ToHexString(image.Rgba).ToLowerInvariant());
                    }
                    catch (Exception exc)
                    {
                        Check($"texture.format({fmt},{bx}x{by})", "no exception", exc.Message);
                    }
                }
            }

            if (textureRoot.TryGetProperty("containers", out var containers))
            {
                var containerIndex = -1;
                foreach (var item in containers.EnumerateArray())
                {
                    containerIndex++;
                    var ext = item.GetProperty("extension").GetString()!;
                    var data = Convert.FromHexString(item.GetProperty("data").GetString()!);
                    try
                    {
                        var image = TextureConverter.Convert(data, ext);
                        Check($"texture.container[{containerIndex}]({ext}) size",
                            $"{item.GetProperty("width").GetInt32()}x{item.GetProperty("height").GetInt32()}",
                            $"{image.Width}x{image.Height}");
                        Check($"texture.container[{containerIndex}]({ext}) rgba",
                            item.GetProperty("rgba").GetString()!,
                            Convert.ToHexString(image.Rgba).ToLowerInvariant());
                    }
                    catch (Exception exc)
                    {
                        Check($"texture.container[{containerIndex}]({ext})", "no exception", exc.Message);
                    }
                }
            }

            // Minimal PNG writer sanity check.
            var png = new ImageData(2, 1, [255, 0, 0, 255, 0, 255, 0, 128]).ToPngBytes();
            Check("texture.png.signature", "89504E470D0A1A0A", Convert.ToHexString(png, 0, 8));
            if (png.Length >= 24)
            {
                Check("texture.png.width", "00000002", Convert.ToHexString(png, 16, 4));
                Check("texture.png.height", "00000001", Convert.ToHexString(png, 20, 4));
            }
        }

        var failuresPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(vectorsPath))!, "texture_failures.json");
        if (textureFailures.Count > 0)
        {
            using var writer = File.CreateText(failuresPath);
            writer.WriteLine("[");
            for (var i = 0; i < textureFailures.Count; i++)
            {
                var (name, expected, actual) = textureFailures[i];
                writer.WriteLine($"  {{\"name\": \"{name}\", \"expected\": \"{expected}\", \"actual\": \"{actual}\"}}{(i + 1 < textureFailures.Count ? "," : "")}");
            }
            writer.WriteLine("]");
        }
        else if (File.Exists(failuresPath))
        {
            File.Delete(failuresPath);
        }

        // Audio/video vectors live next to the algorithm vectors and are optional.
        var audioPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(vectorsPath))!, "audio_vectors.json");
        if (File.Exists(audioPath))
        {
            using var audioDoc = JsonDocument.Parse(File.ReadAllText(audioPath));
            var audioRoot = audioDoc.RootElement;

            if (audioRoot.TryGetProperty("wem_pcm", out var pcmCases))
            {
                foreach (var item in pcmCases.EnumerateArray())
                {
                    var name = item.GetProperty("name").GetString()!;
                    var input = Convert.FromHexString(item.GetProperty("input").GetString()!);
                    Check($"wem.wav({name})", item.GetProperty("output").GetString()!,
                        Convert.ToHexString(Wem.ToWav(input)).ToLowerInvariant());
                    var expectedProbe = item.GetProperty("probe");
                    var info = Wem.Probe(input);
                    Check($"wem.probe.codec({name})", expectedProbe.GetProperty("codec").GetString()!, info.Codec);
                    Check($"wem.probe.channels({name})", expectedProbe.GetProperty("channels").GetInt32().ToString(),
                        info.Channels.ToString());
                    Check($"wem.probe.samples({name})", expectedProbe.GetProperty("duration_samples").GetInt64().ToString(),
                        info.DurationSamples.ToString());
                }
            }

            if (audioRoot.TryGetProperty("wem_vorbis_triad", out var triad))
            {
                var input = Convert.FromHexString(triad.GetProperty("input").GetString()!);
                Check("wem.ogg(triad)", triad.GetProperty("output").GetString()!,
                    Convert.ToHexString(Wem.ToOgg(input)).ToLowerInvariant());
                var expectedProbe = triad.GetProperty("probe");
                var info = Wem.Probe(input);
                Check("wem.probe.codec(triad)", expectedProbe.GetProperty("codec").GetString()!, info.Codec);
                Check("wem.probe.samples(triad)", expectedProbe.GetProperty("duration_samples").GetInt64().ToString(),
                    info.DurationSamples.ToString());
            }

            if (audioRoot.TryGetProperty("wem_opus", out var opusVec))
            {
                var input = Convert.FromHexString(opusVec.GetProperty("input").GetString()!);
                Check("wem.opus", opusVec.GetProperty("output").GetString()!,
                    Convert.ToHexString(Wem.ToOpus(input)).ToLowerInvariant());
                var expectedProbe = opusVec.GetProperty("probe");
                var info = Wem.Probe(input);
                Check("wem.probe.codec(opus)", expectedProbe.GetProperty("codec").GetString()!, info.Codec);
                Check("wem.probe.samples(opus)", expectedProbe.GetProperty("duration_samples").GetInt64().ToString(),
                    info.DurationSamples.ToString());
            }

            if (audioRoot.TryGetProperty("bnk", out var bnkVec))
            {
                var input = Convert.FromHexString(bnkVec.GetProperty("input").GetString()!);
                var media = BnkContainer.ExtractWemMedia(input);
                var expectedFiles = bnkVec.GetProperty("files");
                Check("bnk.fileCount", expectedFiles.GetArrayLength().ToString(), media.Count.ToString());
                var index = 0;
                foreach (var item in expectedFiles.EnumerateArray())
                {
                    var fields = item.EnumerateArray().ToArray();
                    Check($"bnk.file[{index}].id", fields[0].GetString()!, media[index].ShortId.ToString());
                    Check($"bnk.file[{index}].data", fields[1].GetString()!,
                        Convert.ToHexString(media[index].Wem).ToLowerInvariant());
                    index++;
                }
            }

            if (audioRoot.TryGetProperty("nbs", out var nbsVec))
            {
                var input = Convert.FromHexString(nbsVec.GetProperty("input").GetString()!);
                var video = Nbs.Parse(input);
                var expectedInfo = nbsVec.GetProperty("info");
                Check("nbs.width", expectedInfo.GetProperty("width").GetInt32().ToString(), video.Width.ToString());
                Check("nbs.height", expectedInfo.GetProperty("height").GetInt32().ToString(), video.Height.ToString());
                Check("nbs.fps", expectedInfo.GetProperty("fps").GetInt32().ToString(), video.Fps.ToString());
                Check("nbs.frames", expectedInfo.GetProperty("frame_count").GetInt32().ToString(),
                    video.FrameCount.ToString());
                Check("nbs.ivf", nbsVec.GetProperty("ivf").GetString()!,
                    Convert.ToHexString(Nbs.ToIvf(video)).ToLowerInvariant());
                Check("nbs.mkv", nbsVec.GetProperty("mkv").GetString()!,
                    Convert.ToHexString(Nbs.ToMkv(video)).ToLowerInvariant());
                if (video.Audio is { } audio)
                {
                    Check("nbs.audio.seconds", expectedInfo.GetProperty("audio_seconds").GetDouble().ToString("F6"),
                        audio.Seconds.ToString("F6"));
                }
            }
        }

        RunExtraVectors(Path.GetDirectoryName(Path.GetFullPath(vectorsPath))!, Check);

        Console.WriteLine($"selftest: {passed} passed, {failed} failed");
        return failed > 0 ? 1 : 0;
    }

    private static void RunExtraVectors(string testsDirectory, Action<string, string, string> check)
    {
        BindictCommand.RunVectors(testsDirectory, check);
        MeshCommand.RunVectors(testsDirectory, check);
        RunCustomXmlVectors(testsDirectory, check);
        RunId5Vectors(testsDirectory, check);
    }

    private static void RunId5Vectors(string testsDirectory, Action<string, string, string> check)
    {
        var path = Path.Combine(testsDirectory, "id5mapping_vectors.json");
        if (!File.Exists(path))
        {
            return;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            var kind = entry.GetProperty("kind").GetString() ?? "unknown";
            var name = entry.TryGetProperty("name", out var nameElement)
                ? nameElement.GetString() ?? "unnamed"
                : "unnamed";
            var expected = entry.TryGetProperty("expected", out var expectedElement)
                ? expectedElement.GetString() ?? string.Empty
                : string.Empty;
            string actual;
            try
            {
                switch (kind)
                {
                    case "hash":
                    {
                        var input = entry.GetProperty("input").GetString() ?? string.Empty;
                        var seed = entry.TryGetProperty("seed", out var seedElement) ? seedElement.GetUInt32() : 0u;
                        actual = $"fnv1={Fnv.Hash1(input)} xxh32={XxHash.Hash32(Encoding.UTF8.GetBytes(input), seed)}";
                        break;
                    }
                    case "path_lookup":
                    {
                        var index = PathRestorer.GetPathIndex();
                        var key = entry.GetProperty("key").GetUInt32();
                        var item = entry.GetProperty("item").GetUInt32();
                        actual = index?.Lookup(key, item) ?? "MISSING-INDEX";
                        break;
                    }
                    case "wwise_lookup":
                    {
                        var eventName = entry.GetProperty("name").GetString() ?? string.Empty;
                        var index = PathRestorer.GetWwiseEventIndex();
                        actual = index is null
                            ? "MISSING-INDEX"
                            : index.NameByHash.TryGetValue(Fnv.Hash1(eventName), out var resolved)
                                ? resolved
                                : "NOT-FOUND";
                        break;
                    }
                    case "marshal_filename":
                    {
                        var input = Convert.FromHexString(entry.GetProperty("input").GetString() ?? string.Empty);
                        actual = MarshalCodeReader.ReadFilename(input) ?? string.Empty;
                        break;
                    }
                    case "pathindex_roundtrip":
                    {
                        var input = Convert.FromHexString(entry.GetProperty("input").GetString() ?? string.Empty);
                        var buildTime = entry.GetProperty("build_time").GetUInt32();
                        var json = PathIndexJson.BuildJsonText(input);
                        actual = Convert.ToHexString(PathIndexJson.JsonToBinBytes(json, buildTime)).ToLowerInvariant();
                        break;
                    }
                    case "path_index_build":
                    {
                        var paths = entry.GetProperty("paths").EnumerateArray()
                            .Select(item => item.GetString() ?? string.Empty)
                            .ToList();
                        var buildTime = entry.GetProperty("build_time").GetUInt32();
                        actual = Convert.ToHexString(PathIndexBuilder.BuildIndex(paths, buildTime)).ToLowerInvariant();
                        break;
                    }
                    case "pathindex_bundled_json":
                    {
                        var bin = FindBundledPathIndex();
                        if (bin is null)
                        {
                            actual = "MISSING-ASSET";
                        }
                        else
                        {
                            var text = PathIndexJson.BuildJsonText(File.ReadAllBytes(bin));
                            actual = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
                        }
                        break;
                    }
                    default:
                        actual = $"UNKNOWN-KIND: {kind}";
                        break;
                }
            }
            catch (Exception exception)
            {
                actual = $"EXCEPTION: {exception.Message}";
            }
            check($"id5.{kind}({name})", expected, actual);
        }
    }

    private static string? FindBundledPathIndex()
    {
        foreach (var root in AssetPaths.SearchRoots())
        {
            foreach (var candidate in new[]
                     {
                         Path.Combine(root, "id5mapping", "paths", "path_index.bin"),
                         Path.Combine(root, "path_index.bin"),
                     })
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        return null;
    }

    private static void RunCustomXmlVectors(string testsDirectory, Action<string, string, string> check)
    {
        var path = Path.Combine(testsDirectory, "xml_vectors.json");
        if (!File.Exists(path))
        {
            return;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(path));
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            var name = entry.GetProperty("name").GetString() ?? "unnamed";
            var input = Convert.FromHexString(entry.GetProperty("input").GetString() ?? string.Empty);
            var expected = entry.GetProperty("expected").GetString() ?? string.Empty;
            string actual;
            try
            {
                actual = CustomBinXmlExporter.Convert(input);
            }
            catch (Exception exception)
            {
                actual = $"EXCEPTION: {exception.Message}";
            }
            check($"xmlconverter.convert({name})", expected, actual);
        }
    }

    private static uint[] EggPartyTestKeys() =>
    [
        1466294906, 1460669224, 2458039086, 3599020919, 687260292, 2570908058,
        1885258245, 245923009, 1693573352, 2982818590, 3915527071, 2130099908,
        448182585, 3577467894, 1487405185, 2543095131, 909181480, 3482151631,
        2375275383, 3476852186, 4146422541, 4189874407, 1109309880, 1118789293,
        1149249532, 244911082, 3148009823, 11659029, 2003874988, 1243163670,
        3040598709, 3138598474, 3914532381, 1030330554, 4280481443, 237563135,
        1147416806, 3560611495, 3259723289, 4043971164, 2557374349, 813845727,
        4047979994, 2489865706, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 10,
    ];

    private static string? FindVectorsFile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "vectors.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        return null;
    }
}
