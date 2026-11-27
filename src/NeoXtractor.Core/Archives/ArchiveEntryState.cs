namespace NeoXtractor.Core.Archives;

/// <summary>Resource categories used by archive readers and viewers.</summary>
public static class ArchiveEntryCategories
{
    public const string Mesh = "Mesh";
    public const string Texture = "Texture";
    public const string Character = "Character";
    public const string Bank = "Bank";
    public const string Skin = "Skin";
    public const string Xml = "NeoX XML";
    public const string Csb = "Cocos2D UI";
    public const string Other = "Other";
}

/// <summary>Properties of a decoded archive payload.</summary>
[Flags]
public enum ArchiveEntryDataFlags
{
    None = 0,
    Text = 1,
    Nxs3Packed = 2,
    RotorPacked = 4,
    Encrypted = 8,
    Error = 16,
}

/// <summary>Entry load and presentation state.</summary>
[Flags]
public enum ArchiveEntryState
{
    Unloaded = 0,
    Cached = 1,
    PrimaryLoad = 2,
    SecondaryLoad = 4,
}
