namespace NeoXtractor.Core.Mapping;

/// <summary>
/// Registry for game-specific IDX path restoration. Each plugin installs its
/// implementation under its own <c>GamePlugin.GameId</c>; the first registered
/// one becomes the default so opening a package without a game id keeps the
/// previous behaviour.
/// </summary>
public static class PathMapping
{
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, IGameMappingSupport> Supports = new(StringComparer.OrdinalIgnoreCase);
    private static IGameMappingSupport? _default;

    /// <summary>Default implementation used when the package has no game id.</summary>
    public static IGameMappingSupport? Support => _default;

    public static void Register(string gameId, IGameMappingSupport support)
    {
        lock (Gate)
        {
            Supports[gameId] = support;
            _default ??= support;
        }
    }

    /// <summary>Implementation for <paramref name="gameId"/>, or the default.</summary>
    public static IGameMappingSupport? Resolve(string? gameId)
    {
        if (string.IsNullOrEmpty(gameId))
        {
            return _default;
        }
        lock (Gate)
        {
            return Supports.TryGetValue(gameId, out var support) ? support : _default;
        }
    }
}
