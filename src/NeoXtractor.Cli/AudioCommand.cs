using NeoXtractor.Core.Audio;
using NeoXtractor.Core.Audio.Wwise;

namespace NeoXtractor.Cli;

internal static class AudioCommand
{
    /// <summary>Converts WEM audio or lists and exports tracks from an audio bank.</summary>
    public static int Run(Dictionary<string, string> options)
    {
        var file = ArchiveCommandOptions.RequireFile(options);
        var data = File.ReadAllBytes(file);

        var target = options.GetValueOrDefault("target")?.ToLowerInvariant();
        if (AudioBank.IsBank(data) || AudioBank.IsBankExtension(Path.GetExtension(file).TrimStart('.')) ||
            options.ContainsKey("bank"))
        {
            var bank = AudioBank.Open(data);
            if (options.ContainsKey("list"))
            {
                foreach (var track in bank.Tracks)
                {
                    Console.WriteLine(track.Name);
                }
                return 0;
            }

            var directory = options.GetValueOrDefault("out") ?? (file + "_bank");
            var exported = 0;
            for (var index = 0; index < bank.Tracks.Count; index++)
            {
                var track = bank.Tracks[index];
                try
                {
                    var clip = bank.ReadTrack(index).ConvertTo(target);
                    Directory.CreateDirectory(directory);
                    File.WriteAllBytes(Path.Combine(directory, $"{track.FileStem}.{clip.Extension}"), clip.Data);
                    exported++;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    Console.Error.WriteLine($"{track.Name}: {error.Message}");
                }
            }
            Console.WriteLine($"Done: {exported}/{bank.Tracks.Count} tracks exported -> {directory}");
            return exported == bank.Tracks.Count ? 0 : 1;
        }

        if (target is null)
        {
            target = Wem.Probe(data).Codec switch
            {
                "opus" => "opus",
                "pcm" => "wav",
                _ => "ogg",
            };
        }

        var result = new AudioClip(data, "wem").ConvertTo(target);
        var output = options.GetValueOrDefault("out") ?? Path.ChangeExtension(file, result.Extension);
        File.WriteAllBytes(output, result.Data);
        Console.WriteLine($"{data.Length} bytes -> {result.Data.Length} bytes -> {output}");
        return 0;
    }
}
