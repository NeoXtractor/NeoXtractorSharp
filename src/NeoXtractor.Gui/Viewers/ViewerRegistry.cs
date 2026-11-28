namespace NeoXtractor.Gui.Viewers;

/// <summary>Viewer ordering and best-viewer selection (gui/utils/viewer.py).</summary>
public static class ViewerRegistry
{
    public static IReadOnlyList<Func<ViewerBase>> Factories { get; } = new Func<ViewerBase>[]
    {
        () => new HexViewer(),
        () => new CodeEditorViewer(),
        () => new TextureViewer(),
        () => new MeshViewer(),
        () => new AudioBankViewer(),
        () => new AudioViewer(),
        () => new VideoViewer(),
        () => new CocosViewer(),
        () => new PycViewer(),
    };

    public static List<ViewerBase> CreateAll() => Factories.Select(factory => factory()).ToList();

    public static int FindBestViewerIndex(IReadOnlyList<ViewerBase> viewers, string extension, bool isText)
    {
        var normalized = extension.TrimStart('.').ToLowerInvariant();
        for (var i = 0; i < viewers.Count; i++)
        {
            if (viewers[i].Accepts(normalized))
            {
                return i;
            }
        }

        for (var i = 0; i < viewers.Count; i++)
        {
            if (isText && viewers[i] is CodeEditorViewer)
            {
                return i;
            }
        }

        for (var i = 0; i < viewers.Count; i++)
        {
            if (viewers[i] is HexViewer)
            {
                return i;
            }
        }

        return -1;
    }
}
