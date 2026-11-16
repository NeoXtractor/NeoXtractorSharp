namespace NeoXtractor.Core.Plugins;

/// <summary>
/// A CLI command contributed by a game plugin. The host dispatches unknown
/// command names to the installed plugins, so game-specific tooling (index
/// builders, converters) no longer has to live in the CLI project.
/// </summary>
public interface IGameCommand
{
    /// <summary>Command name as typed on the command line, e.g. <c>pathindex</c>.</summary>
    string Name { get; }

    /// <summary>One-line usage shown by <c>--help</c>.</summary>
    string Usage { get; }

    /// <summary>Runs the command; returns the process exit code.</summary>
    int Run(IReadOnlyDictionary<string, string> options);
}
