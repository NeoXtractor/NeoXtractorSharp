using NeoXtractor.Core.Video.NewBasis;

namespace NeoXtractor.Cli;

internal static class NbsCommand
{
    /// <summary>Parse a NewBasis .nbs file and export IVF/MKV or print stream info.</summary>
    public static int Run(Dictionary<string, string> options)
    {
        var file = ArchiveCommandOptions.RequireFile(options);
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
}
