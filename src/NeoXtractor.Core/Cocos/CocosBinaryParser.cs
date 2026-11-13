using System.Text.Json.Nodes;

namespace NeoXtractor.Core.Cocos;

/// <summary>
/// Parser for binary Cocos Studio UI files (.csb), a FlatBuffers container.
/// Straight port of CocosBinaryParser in
/// gui/widgets/viewers/cocos_viewer/cocos_parser.py (document shape, field slots
/// and pruning rules are kept identical).
/// </summary>
public sealed class CocosBinaryParser
{
    private const int MaxNodeDepth = 256;

    private static readonly string[] PointNames = ["x", "y"];
    private static readonly string[] SizeNames = ["width", "height"];
    private static readonly string[] RectNames = ["x", "y", "width", "height"];
    private static readonly string[] BlendNames = ["src", "dst"];

    private readonly FlatBufferReader _reader;
    private readonly string _sourceName;

    private CocosBinaryParser(byte[] data, string sourceName)
    {
        _reader = new FlatBufferReader(data);
        _sourceName = sourceName;
    }

    /// <summary>
    /// Parses a .csb payload and returns the same JSON document as the Python
    /// parser. Never throws: malformed input yields an object containing an
    /// "error" string instead of a partial document.
    /// </summary>
    public static JsonNode Parse(byte[] data, string sourceName)
    {
        try
        {
            return new CocosBinaryParser(data, sourceName).ParseDocument();
        }
        catch (Exception ex)
        {
            return new JsonObject
            {
                ["format"] = "cocos-csb",
                ["source"] = sourceName,
                ["error"] = ex.Message,
            };
        }
    }

    private JsonNode ParseDocument()
    {
        var root = _reader.Root() ??
            throw new InvalidDataException("Not a FlatBuffer: root table is out of range.");

        var nodeTree = _reader.Table(root, 10);

        var document = new JsonObject();
        Add(document, "format", JsonValue.Create("cocos-csb"));
        Add(document, "source", JsonValue.Create(_sourceName));
        Add(document, "version", Text(_reader.String(root, 4)));
        Add(document, "textures", StringArray(_reader.VectorStrings(root, 6)));
        Add(document, "texturePngs", StringArray(_reader.VectorStrings(root, 8)));
        Add(document, "animationCount", JsonValue.Create(_reader.VectorTables(root, 14).Count));
        Add(document, "animation", ParseAction(root));
        Add(document, "root", ParseNode(nodeTree, 0));

        document["stats"] = BuildStats(document["root"] as JsonObject);
        return document;
    }

    private JsonObject? ParseAction(FlatBufferTable? root)
    {
        var action = _reader.Table(root, 12);
        if (action is null)
        {
            return null;
        }

        var clips = new JsonArray();
        foreach (var item in _reader.VectorTables(root, 14))
        {
            var clip = new JsonObject();
            Add(clip, "name", Text(_reader.String(item, 4)));
            Add(clip, "startIndex", JsonValue.Create(_reader.Int32(item, 6)));
            Add(clip, "endIndex", JsonValue.Create(_reader.Int32(item, 8)));
            clips.Add(clip);
        }

        var timelines = new JsonArray();
        foreach (var item in _reader.VectorTables(action, 8))
        {
            var timeline = ParseTimeline(item);
            if (timeline is { Count: > 0 })
            {
                timelines.Add(timeline);
            }
        }

        var animationNames = new JsonArray();
        foreach (var clip in clips)
        {
            if (clip is JsonObject clipObject &&
                clipObject.TryGetPropertyValue("name", out var nameNode) &&
                nameNode is JsonValue nameValue &&
                nameValue.TryGetValue<string>(out var name) &&
                !string.IsNullOrEmpty(name))
            {
                animationNames.Add(name);
            }
        }

        var tags = new HashSet<int>();
        foreach (var timeline in timelines)
        {
            if (timeline is JsonObject timelineObject &&
                timelineObject.TryGetPropertyValue("actionTag", out var tagNode) &&
                tagNode is JsonValue tagValue &&
                tagValue.TryGetValue<int>(out int tag))
            {
                tags.Add(tag);
            }
        }

        var result = new JsonObject();
        Add(result, "duration", JsonValue.Create(_reader.Int32(action, 4)));
        Add(result, "speed", JsonValue.Create(_reader.Float32(action, 6)));
        Add(result, "currentAnimationName", Text(_reader.String(action, 10)));
        Add(result, "timelineCount", JsonValue.Create(timelines.Count));
        Add(result, "animatedNodeCount", JsonValue.Create(tags.Count));
        Add(result, "animationCount", JsonValue.Create(clips.Count));
        Add(result, "animationNames", animationNames);
        Add(result, "clips", clips);
        Add(result, "timelines", timelines);
        return result;
    }

    private JsonObject? ParseTimeline(FlatBufferTable? table)
    {
        if (table is null)
        {
            return null;
        }

        var frames = new JsonArray();
        foreach (var item in _reader.VectorTables(table, 8))
        {
            var frame = ParseFrame(item);
            if (frame is { Count: > 0 })
            {
                frames.Add(frame);
            }
        }

        var result = new JsonObject();
        Add(result, "property", Text(_reader.String(table, 4)));
        Add(result, "actionTag", JsonValue.Create(_reader.Int32(table, 6)));
        Add(result, "frames", frames);
        return result;
    }

    private JsonObject? ParseFrame(FlatBufferTable? table)
    {
        if (table is null)
        {
            return null;
        }

        var pointFrame = _reader.Table(table, 4);
        if (pointFrame is not null)
        {
            return FrameWithValue(
                pointFrame,
                _reader.StructFloats(pointFrame, 8, 2, PointNames));
        }

        var scaleFrame = _reader.Table(table, 6);
        if (scaleFrame is not null)
        {
            return FrameWithValue(
                scaleFrame,
                _reader.StructFloats(scaleFrame, 8, 2, PointNames));
        }

        var colorFrame = _reader.Table(table, 8);
        if (colorFrame is not null)
        {
            return FrameWithValue(colorFrame, _reader.Color(colorFrame, 8));
        }

        var textureFrame = _reader.Table(table, 10);
        if (textureFrame is not null)
        {
            return FrameWithValue(
                textureFrame,
                Resource(_reader.Table(textureFrame, 8)));
        }

        var eventFrame = _reader.Table(table, 12);
        if (eventFrame is not null)
        {
            return FrameWithValue(eventFrame, Text(_reader.String(eventFrame, 8)));
        }

        var intFrame = _reader.Table(table, 14);
        if (intFrame is not null)
        {
            return FrameWithValue(intFrame, JsonValue.Create(_reader.Int32(intFrame, 8)));
        }

        var boolFrame = _reader.Table(table, 16);
        if (boolFrame is not null)
        {
            return FrameWithValue(boolFrame, JsonValue.Create(_reader.Bool(boolFrame, 8, true)));
        }

        var innerActionFrame = _reader.Table(table, 18);
        if (innerActionFrame is not null)
        {
            var value = new JsonObject();
            Add(value, "innerActionType", JsonValue.Create(_reader.Int32(innerActionFrame, 8)));
            Add(value, "currentAnimationName", Text(_reader.String(innerActionFrame, 10)));
            Add(value, "singleFrameIndex", JsonValue.Create(_reader.Int32(innerActionFrame, 12)));
            return FrameWithValue(innerActionFrame, value);
        }

        var blendFrame = _reader.Table(table, 20);
        if (blendFrame is not null)
        {
            return FrameWithValue(
                blendFrame,
                _reader.StructFloats(blendFrame, 8, 2, BlendNames));
        }

        return null;
    }

    private JsonObject FrameWithValue(FlatBufferTable frame, JsonNode? value)
    {
        var result = new JsonObject();
        Add(result, "frameIndex", JsonValue.Create(_reader.Int32(frame, 4)));
        Add(result, "tween", JsonValue.Create(_reader.Bool(frame, 6, true)));
        Add(result, "value", value);
        return result;
    }

    private JsonObject? ParseNode(FlatBufferTable? nodeTree, int depth)
    {
        if (nodeTree is null || depth > MaxNodeDepth)
        {
            return null;
        }

        string classname = _reader.String(nodeTree, 4) ?? "Unknown";
        var optionsWrapper = _reader.Table(nodeTree, 8);
        var options = _reader.Table(optionsWrapper, 4);
        var (widget, details) = ParseOptions(classname, options);

        var children = new JsonArray();
        foreach (var child in _reader.VectorTables(nodeTree, 6))
        {
            var node = ParseNode(child, depth + 1);
            if (node is { Count: > 0 })
            {
                children.Add(node);
            }
        }

        var result = new JsonObject();
        Add(result, "classname", JsonValue.Create(classname));
        Add(result, "customClassName", Text(_reader.String(nodeTree, 10)));
        foreach (var pair in widget)
        {
            result[pair.Key] = pair.Value?.DeepClone();
        }

        Add(result, "details", details);
        Add(result, "children", children);
        return result;
    }

    private (JsonObject Widget, JsonObject? Details) ParseOptions(string classname, FlatBufferTable? options)
    {
        var widget = BaseWidget(classname, options);

        switch (classname)
        {
            case "Node":
            case "SingleNode":
                return (widget, null);

            case "Sprite":
            case "Particle":
            {
                var details = new JsonObject();
                Add(details, "resource", Resource(_reader.Table(options, 6)));
                Add(details, "blendFunc", _reader.StructFloats(options, 8, 2, BlendNames));
                return (widget, details);
            }

            case "Panel":
            {
                var details = new JsonObject();
                Add(details, "backgroundResource", Resource(_reader.Table(options, 6)));
                Add(details, "clipEnabled", JsonValue.Create(_reader.Bool(options, 8)));
                Add(details, "backgroundColor", _reader.Color(options, 10));
                Add(details, "backgroundStartColor", _reader.Color(options, 12));
                Add(details, "backgroundEndColor", _reader.Color(options, 14));
                Add(details, "colorType", JsonValue.Create(_reader.Int32(options, 16)));
                Add(details, "backgroundColorOpacity", JsonValue.Create(_reader.UInt8(options, 18, 255)));
                Add(details, "colorVector", _reader.StructFloats(options, 20, 2, PointNames));
                Add(details, "capInsets", _reader.StructFloats(options, 22, 4, RectNames));
                Add(details, "scale9Size", _reader.StructFloats(options, 24, 2, SizeNames));
                Add(details, "backgroundScale9Enabled", JsonValue.Create(_reader.Bool(options, 26)));
                return (widget, details);
            }

            case "Button":
            {
                var details = new JsonObject();
                Add(details, "normalResource", Resource(_reader.Table(options, 6)));
                Add(details, "pressedResource", Resource(_reader.Table(options, 8)));
                Add(details, "disabledResource", Resource(_reader.Table(options, 10)));
                Add(details, "fontResource", Resource(_reader.Table(options, 12)));
                Add(details, "text", Text(_reader.String(options, 14)));
                Add(details, "fontName", Text(_reader.String(options, 16)));
                Add(details, "fontSize", JsonValue.Create(_reader.Int32(options, 18)));
                Add(details, "textColor", _reader.Color(options, 20));
                Add(details, "capInsets", _reader.StructFloats(options, 22, 4, RectNames));
                Add(details, "scale9Size", _reader.StructFloats(options, 24, 2, SizeNames));
                Add(details, "scale9Enabled", JsonValue.Create(_reader.Bool(options, 26)));
                Add(details, "displayState", JsonValue.Create(_reader.UInt8(options, 28, 1)));
                Add(details, "outlineEnabled", JsonValue.Create(_reader.Bool(options, 30)));
                Add(details, "outlineColor", _reader.Color(options, 32));
                Add(details, "outlineSize", JsonValue.Create(_reader.Int32(options, 34, 1)));
                Add(details, "shadowEnabled", JsonValue.Create(_reader.Bool(options, 36)));
                Add(details, "shadowColor", _reader.Color(options, 38));
                Add(details, "shadowOffset", ShadowOffset(options, 40, 42));
                Add(details, "shadowBlurRadius", JsonValue.Create(_reader.Int32(options, 44)));
                Add(details, "localized", JsonValue.Create(_reader.Bool(options, 46)));
                return (widget, details);
            }

            case "CheckBox":
            {
                var details = new JsonObject();
                Add(details, "backgroundResource", Resource(_reader.Table(options, 6)));
                Add(details, "backgroundSelectedResource", Resource(_reader.Table(options, 8)));
                Add(details, "frontCrossResource", Resource(_reader.Table(options, 10)));
                Add(details, "backgroundDisabledResource", Resource(_reader.Table(options, 12)));
                Add(details, "frontCrossDisabledResource", Resource(_reader.Table(options, 14)));
                Add(details, "selected", JsonValue.Create(_reader.Bool(options, 16, true)));
                Add(details, "displayState", JsonValue.Create(_reader.UInt8(options, 18, 1)));
                return (widget, details);
            }

            case "ImageView":
            {
                var details = new JsonObject();
                Add(details, "resource", Resource(_reader.Table(options, 6)));
                Add(details, "capInsets", _reader.StructFloats(options, 8, 4, RectNames));
                Add(details, "scale9Size", _reader.StructFloats(options, 10, 2, SizeNames));
                Add(details, "scale9Enabled", JsonValue.Create(_reader.Bool(options, 12)));
                return (widget, details);
            }

            case "TextAtlas":
            {
                var details = new JsonObject();
                Add(details, "charMapResource", Resource(_reader.Table(options, 6)));
                Add(details, "text", Text(_reader.String(options, 8)));
                Add(details, "startCharMap", Text(_reader.String(options, 10)));
                Add(details, "itemWidth", JsonValue.Create(_reader.Int32(options, 12)));
                Add(details, "itemHeight", JsonValue.Create(_reader.Int32(options, 14)));
                return (widget, details);
            }

            case "Text":
            {
                var details = new JsonObject();
                Add(details, "fontResource", Resource(_reader.Table(options, 6)));
                Add(details, "fontName", Text(_reader.String(options, 8)));
                Add(details, "fontSize", JsonValue.Create(_reader.Int32(options, 10)));
                Add(details, "text", Text(_reader.String(options, 12)));
                Add(details, "areaSize", AreaSize(options, 14, 16));
                Add(details, "horizontalAlignment", JsonValue.Create(_reader.Int32(options, 18)));
                Add(details, "verticalAlignment", JsonValue.Create(_reader.Int32(options, 20)));
                Add(details, "touchScaleEnable", JsonValue.Create(_reader.Bool(options, 22)));
                Add(details, "customSize", JsonValue.Create(_reader.Bool(options, 24)));
                Add(details, "outlineEnabled", JsonValue.Create(_reader.Bool(options, 26)));
                Add(details, "outlineColor", _reader.Color(options, 28));
                Add(details, "outlineSize", JsonValue.Create(_reader.Int32(options, 30, 1)));
                Add(details, "shadowEnabled", JsonValue.Create(_reader.Bool(options, 32)));
                Add(details, "shadowColor", _reader.Color(options, 34));
                Add(details, "shadowOffset", ShadowOffset(options, 36, 38));
                Add(details, "shadowBlurRadius", JsonValue.Create(_reader.Int32(options, 40)));
                Add(details, "localized", JsonValue.Create(_reader.Bool(options, 42)));
                return (widget, details);
            }

            case "TextField":
            {
                var details = new JsonObject();
                Add(details, "fontResource", Resource(_reader.Table(options, 6)));
                Add(details, "fontName", Text(_reader.String(options, 8)));
                Add(details, "fontSize", JsonValue.Create(_reader.Int32(options, 10)));
                Add(details, "text", Text(_reader.String(options, 12)));
                Add(details, "placeholder", Text(_reader.String(options, 14)));
                Add(details, "passwordEnabled", JsonValue.Create(_reader.Bool(options, 16)));
                Add(details, "passwordMask", Text(_reader.String(options, 18)));
                Add(details, "maxLengthEnabled", JsonValue.Create(_reader.Bool(options, 20)));
                Add(details, "maxLength", JsonValue.Create(_reader.Int32(options, 22)));
                Add(details, "areaSize", AreaSize(options, 24, 26));
                Add(details, "customSize", JsonValue.Create(_reader.Bool(options, 28)));
                Add(details, "localized", JsonValue.Create(_reader.Bool(options, 30)));
                return (widget, details);
            }

            case "LoadingBar":
            {
                var details = new JsonObject();
                Add(details, "resource", Resource(_reader.Table(options, 6)));
                Add(details, "percent", JsonValue.Create(_reader.Int32(options, 8, 80)));
                Add(details, "direction", JsonValue.Create(_reader.Int32(options, 10)));
                return (widget, details);
            }

            case "Slider":
            {
                var details = new JsonObject();
                Add(details, "barResource", Resource(_reader.Table(options, 6)));
                Add(details, "ballNormalResource", Resource(_reader.Table(options, 8)));
                Add(details, "ballPressedResource", Resource(_reader.Table(options, 10)));
                Add(details, "ballDisabledResource", Resource(_reader.Table(options, 12)));
                Add(details, "progressBarResource", Resource(_reader.Table(options, 14)));
                Add(details, "percent", JsonValue.Create(_reader.Int32(options, 16, 50)));
                Add(details, "displayState", JsonValue.Create(_reader.UInt8(options, 18, 1)));
                return (widget, details);
            }

            case "ScrollView":
            {
                var details = new JsonObject();
                Add(details, "backgroundResource", Resource(_reader.Table(options, 6)));
                Add(details, "clipEnabled", JsonValue.Create(_reader.Bool(options, 8)));
                Add(details, "backgroundColor", _reader.Color(options, 10));
                Add(details, "backgroundStartColor", _reader.Color(options, 12));
                Add(details, "backgroundEndColor", _reader.Color(options, 14));
                Add(details, "colorType", JsonValue.Create(_reader.Int32(options, 16)));
                Add(details, "backgroundColorOpacity", JsonValue.Create(_reader.UInt8(options, 18, 255)));
                Add(details, "colorVector", _reader.StructFloats(options, 20, 2, PointNames));
                Add(details, "capInsets", _reader.StructFloats(options, 22, 4, RectNames));
                Add(details, "scale9Size", _reader.StructFloats(options, 24, 2, SizeNames));
                Add(details, "backgroundScale9Enabled", JsonValue.Create(_reader.Bool(options, 26)));
                Add(details, "innerSize", _reader.StructFloats(options, 28, 2, SizeNames));
                Add(details, "direction", JsonValue.Create(_reader.Int32(options, 30)));
                Add(details, "bounceEnabled", JsonValue.Create(_reader.Bool(options, 32)));
                Add(details, "scrollbarEnabled", JsonValue.Create(_reader.Bool(options, 34, true)));
                Add(details, "scrollbarAutoHide", JsonValue.Create(_reader.Bool(options, 36, true)));
                Add(details, "scrollbarAutoHideTime", JsonValue.Create(_reader.Float32(options, 38, 0.2)));
                return (widget, details);
            }

            case "ListView":
            {
                var details = new JsonObject();
                Add(details, "backgroundResource", Resource(_reader.Table(options, 6)));
                Add(details, "clipEnabled", JsonValue.Create(_reader.Bool(options, 8)));
                Add(details, "backgroundColor", _reader.Color(options, 10));
                Add(details, "backgroundStartColor", _reader.Color(options, 12));
                Add(details, "backgroundEndColor", _reader.Color(options, 14));
                Add(details, "colorType", JsonValue.Create(_reader.Int32(options, 16)));
                Add(details, "backgroundColorOpacity", JsonValue.Create(_reader.UInt8(options, 18, 255)));
                Add(details, "colorVector", _reader.StructFloats(options, 20, 2, PointNames));
                Add(details, "capInsets", _reader.StructFloats(options, 22, 4, RectNames));
                Add(details, "scale9Size", _reader.StructFloats(options, 24, 2, SizeNames));
                Add(details, "backgroundScale9Enabled", JsonValue.Create(_reader.Bool(options, 26)));
                Add(details, "innerSize", _reader.StructFloats(options, 28, 2, SizeNames));
                Add(details, "direction", JsonValue.Create(_reader.Int32(options, 30)));
                Add(details, "bounceEnabled", JsonValue.Create(_reader.Bool(options, 32)));
                Add(details, "itemMargin", JsonValue.Create(_reader.Int32(options, 34)));
                Add(details, "directionType", Text(_reader.String(options, 36)));
                Add(details, "horizontalType", Text(_reader.String(options, 38)));
                Add(details, "verticalType", Text(_reader.String(options, 40)));
                return (widget, details);
            }

            case "RichTextEx":
            {
                var details = new JsonObject();
                Add(details, "text", Text(_reader.String(options, 40)));
                Add(details, "horizontalAlignment", JsonValue.Create(1));
                Add(details, "verticalAlignment", JsonValue.Create(1));
                return (widget, details);
            }

            case "ProjectNode":
            {
                var details = new JsonObject();
                Add(details, "projectFile", Text(_reader.String(options, 6)));
                Add(details, "innerActionSpeed", JsonValue.Create(_reader.Float32(options, 8)));
                return (widget, details);
            }

            default:
                return (widget, null);
        }
    }

    private JsonObject BaseWidget(string classname, FlatBufferTable? options)
    {
        if (options is null)
        {
            return new JsonObject();
        }

        return classname == "Node"
            ? Widget(options)
            : Widget(_reader.Table(options, 4));
    }

    private JsonObject Widget(FlatBufferTable? table)
    {
        if (table is null)
        {
            return new JsonObject();
        }

        var widget = new JsonObject();
        Add(widget, "name", Text(_reader.String(table, 4)));
        Add(widget, "actionTag", JsonValue.Create(_reader.Int32(table, 6)));
        Add(widget, "rotationSkew", _reader.StructFloats(table, 8, 2, PointNames));
        Add(widget, "zOrder", JsonValue.Create(_reader.Int32(table, 10)));
        Add(widget, "visible", JsonValue.Create(_reader.Bool(table, 12, true)));
        Add(widget, "alpha", JsonValue.Create(_reader.UInt8(table, 14, 255)));
        Add(widget, "tag", JsonValue.Create(_reader.Int32(table, 16)));
        Add(widget, "position", _reader.StructFloats(table, 18, 2, PointNames));
        Add(widget, "scale", _reader.StructFloats(table, 20, 2, PointNames));
        Add(widget, "anchorPoint", _reader.StructFloats(table, 22, 2, PointNames));
        Add(widget, "color", _reader.Color(table, 24));
        Add(widget, "size", _reader.StructFloats(table, 26, 2, SizeNames));
        Add(widget, "flipX", JsonValue.Create(_reader.Bool(table, 28)));
        Add(widget, "flipY", JsonValue.Create(_reader.Bool(table, 30)));
        Add(widget, "ignoreSize", JsonValue.Create(_reader.Bool(table, 32)));
        Add(widget, "touchEnabled", JsonValue.Create(_reader.Bool(table, 34)));
        Add(widget, "frameEvent", Text(_reader.String(table, 36)));
        Add(widget, "customProperty", Text(_reader.String(table, 38)));
        Add(widget, "callBackType", Text(_reader.String(table, 40)));
        Add(widget, "callBackName", Text(_reader.String(table, 42)));
        Add(widget, "layoutComponent", LayoutComponent(_reader.Table(table, 44)));
        return widget;
    }

    private JsonObject? LayoutComponent(FlatBufferTable? table)
    {
        if (table is null)
        {
            return null;
        }

        var layout = new JsonObject();
        Add(layout, "positionXPercentEnabled", JsonValue.Create(_reader.Bool(table, 4)));
        Add(layout, "positionYPercentEnabled", JsonValue.Create(_reader.Bool(table, 6)));
        Add(layout, "positionXPercent", JsonValue.Create(_reader.Float32(table, 8)));
        Add(layout, "positionYPercent", JsonValue.Create(_reader.Float32(table, 10)));
        Add(layout, "sizeXPercentEnabled", JsonValue.Create(_reader.Bool(table, 12)));
        Add(layout, "sizeYPercentEnabled", JsonValue.Create(_reader.Bool(table, 14)));
        Add(layout, "sizeXPercent", JsonValue.Create(_reader.Float32(table, 16)));
        Add(layout, "sizeYPercent", JsonValue.Create(_reader.Float32(table, 18)));
        Add(layout, "stretchHorizontalEnabled", JsonValue.Create(_reader.Bool(table, 20)));
        Add(layout, "stretchVerticalEnabled", JsonValue.Create(_reader.Bool(table, 22)));
        Add(layout, "horizontalEdge", Text(_reader.String(table, 24)));
        Add(layout, "verticalEdge", Text(_reader.String(table, 26)));
        Add(layout, "leftMargin", JsonValue.Create(_reader.Float32(table, 28)));
        Add(layout, "rightMargin", JsonValue.Create(_reader.Float32(table, 30)));
        Add(layout, "topMargin", JsonValue.Create(_reader.Float32(table, 32)));
        Add(layout, "bottomMargin", JsonValue.Create(_reader.Float32(table, 34)));
        return layout;
    }

    private JsonObject? Resource(FlatBufferTable? table)
    {
        if (table is null)
        {
            return null;
        }

        string? path = _reader.String(table, 4);
        string? plist = _reader.String(table, 6);
        int resourceType = _reader.Int32(table, 8);

        if (path is null && plist is null)
        {
            return null;
        }

        var resource = new JsonObject();
        Add(resource, "path", Text(path));
        Add(resource, "plist", Text(plist));
        Add(resource, "resourceType", JsonValue.Create(resourceType));
        Add(resource, "kind", JsonValue.Create(string.IsNullOrEmpty(plist) ? "normal" : "plist"));
        return resource;
    }

    private JsonObject AreaSize(FlatBufferTable? table, int widthSlot, int heightSlot)
    {
        var size = new JsonObject();
        Add(size, "width", JsonValue.Create(_reader.Int32(table, widthSlot)));
        Add(size, "height", JsonValue.Create(_reader.Int32(table, heightSlot)));
        return size;
    }

    private JsonObject ShadowOffset(FlatBufferTable? table, int xSlot, int ySlot)
    {
        var offset = new JsonObject();
        Add(offset, "x", JsonValue.Create(_reader.Float32(table, xSlot, 2)));
        Add(offset, "y", JsonValue.Create(_reader.Float32(table, ySlot, -2)));
        return offset;
    }

    private static JsonObject BuildStats(JsonObject? root)
    {
        var stats = new JsonObject();
        if (root is null)
        {
            stats["nodeCount"] = 0;
            stats["classCounts"] = new JsonObject();
            stats["resourceCount"] = 0;
            stats["resources"] = new JsonArray();
            return stats;
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var insertionOrder = new List<string>();
        var resources = new SortedSet<string>(StringComparer.Ordinal);

        int Walk(JsonObject node)
        {
            string classname = "Unknown";
            if (node.TryGetPropertyValue("classname", out var classNode) &&
                classNode is JsonValue classValue &&
                classValue.TryGetValue<string>(out var name))
            {
                classname = name;
            }

            if (!counts.ContainsKey(classname))
            {
                insertionOrder.Add(classname);
            }

            counts.TryGetValue(classname, out int current);
            counts[classname] = current + 1;

            if (node.TryGetPropertyValue("details", out var detailsNode) && detailsNode is JsonObject details)
            {
                CollectResourcePaths(details, resources);
            }

            int total = 1;
            if (node.TryGetPropertyValue("children", out var childrenNode) && childrenNode is JsonArray children)
            {
                foreach (var child in children)
                {
                    if (child is JsonObject childObject)
                    {
                        total += Walk(childObject);
                    }
                }
            }

            return total;
        }

        int nodeCount = Walk(root);

        var classCounts = new JsonObject();
        foreach (string key in insertionOrder.OrderByDescending(key => counts[key]))
        {
            classCounts[key] = counts[key];
        }

        var resourceArray = new JsonArray();
        foreach (string path in resources)
        {
            resourceArray.Add(path);
        }

        stats["nodeCount"] = nodeCount;
        stats["classCounts"] = classCounts;
        stats["resourceCount"] = resources.Count;
        stats["resources"] = resourceArray;
        return stats;
    }

    private static void CollectResourcePaths(JsonNode? value, ISet<string> results)
    {
        switch (value)
        {
            case JsonObject obj:
                if (obj.TryGetPropertyValue("path", out var pathNode) &&
                    pathNode is JsonValue pathValue &&
                    pathValue.TryGetValue<string>(out var path))
                {
                    results.Add(path);
                }

                foreach (var pair in obj)
                {
                    CollectResourcePaths(pair.Value, results);
                }

                break;

            case JsonArray array:
                foreach (var item in array)
                {
                    CollectResourcePaths(item, results);
                }

                break;
        }
    }

    private static JsonArray StringArray(List<string> values)
    {
        var array = new JsonArray();
        foreach (string value in values)
        {
            array.Add(JsonValue.Create(value));
        }

        return array;
    }

    private static JsonNode? Text(string? value) => value is null ? null : JsonValue.Create(value);

    /// <summary>
    /// Mirrors Python's _prune for dictionaries: null and empty containers are
    /// omitted, everything else (including 0, false and "") is kept.
    /// </summary>
    private static void Add(JsonObject target, string key, JsonNode? value)
    {
        switch (value)
        {
            case null:
                return;
            case JsonObject obj when obj.Count == 0:
                return;
            case JsonArray array when array.Count == 0:
                return;
        }

        target[key] = value;
    }
}
