using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace NeoXtractor.Core.Infrastructure;

/// <summary>
/// Build information facade (core/build_info.py).
///
/// The Python build writes build/_build_info.py at packaging time. The .NET
/// port reads the same data from the assembly: the informational version,
/// optional AssemblyMetadata("CommitHash"/"Branch") values and the PE header
/// timestamp for the build time.
/// </summary>
public static class BuildInfo
{
    private static readonly string? InformationalVersionValue;
    private static readonly string? CommitHashValue;
    private static readonly string? BranchValue;

    static BuildInfo()
    {
        var assembly = typeof(BuildInfo).Assembly;

        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            // Strip the "+<commit>" suffix MSBuild appends to the informational version.
            var plus = informational.IndexOf('+');
            InformationalVersionValue = (plus >= 0 ? informational[..plus] : informational).Trim();
            if (plus >= 0 && plus + 1 < informational.Length)
            {
                CommitHashValue = informational[(plus + 1)..].Trim();
            }
        }

        foreach (var metadata in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
        {
            switch (metadata.Key)
            {
                case "CommitHash" when string.IsNullOrEmpty(CommitHashValue):
                    CommitHashValue = metadata.Value;
                    break;
                case "Branch":
                    BranchValue = metadata.Value;
                    break;
            }
        }
    }

    /// <summary>True when the build carries version information (is_release).</summary>
    public static bool IsRelease => !string.IsNullOrEmpty(Version);

    /// <summary>Build version, or null when this is a development build.</summary>
    public static string? Version => InformationalVersionValue;

    /// <summary>Build time from the PE header timestamp, or null when unavailable.</summary>
    public static DateTime? BuildTime => ReadBuildTime();

    /// <summary>Source commit hash, or null when unavailable.</summary>
    public static string? CommitHash => CommitHashValue;

    /// <summary>Source branch name, or null when unavailable.</summary>
    public static string? Branch => BranchValue;

    /// <summary>Short commit hash used by --version, matching Python's commit_hash[:7].</summary>
    public static string ShortCommitHash =>
        string.IsNullOrEmpty(CommitHashValue)
            ? "unknown"
            : (CommitHashValue.Length <= 7 ? CommitHashValue : CommitHashValue[..7]);

    private static DateTime? ReadBuildTime()
    {
        try
        {
            var location = typeof(BuildInfo).Assembly.Location;
            if (string.IsNullOrEmpty(location) || !File.Exists(location))
            {
                return null;
            }

            using var stream = File.OpenRead(location);
            using var reader = new PEReader(stream);
            var stamp = reader.PEHeaders.CoffHeader.TimeDateStamp;
            if (stamp == 0)
            {
                return null;
            }

            // Deterministic builds store a content hash here instead of a real
            // timestamp, so drop values that cannot be a sane build date.
            var time = DateTimeOffset.FromUnixTimeSeconds((uint)stamp).LocalDateTime;
            return time.Year is >= 2000 and <= 2100 ? time : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
