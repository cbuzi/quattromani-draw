using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Quattromani.Core;

/// <summary>Document file format (.quattromani): readable JSON, with everything needed to rebuild the identical drawing.</summary>
public static partial class DocumentFile
{
    public const string Extension = ".quattromani";
    public const int CurrentVersion = 1;

    // ---- DTOs (the shape of the file) ---------------------------------------------------------------

    sealed class FileDto
    {
        public string Format { get; set; } = "quattromani";
        public int Version { get; set; } = CurrentVersion;
        public int NextId { get; set; }
        public List<PageDto> Pages { get; set; } = [];
    }

    sealed class PageDto
    {
        public string Name { get; set; } = "";
        public double Width { get; set; }
        public double Height { get; set; }
        public List<Guide>? Guides { get; set; }
        public List<LayerDto> Layers { get; set; } = [];
        /// <summary>Index of the active layer; omitted if it is the first.</summary>
        public int? ActiveLayer { get; set; }
    }

    sealed class LayerDto
    {
        public string Name { get; set; } = "";
        public bool? Hidden { get; set; }
        public bool? Locked { get; set; }
        public List<ObjDto> Objects { get; set; } = [];
    }

    sealed class LineDto
    {
        public string Text { get; set; } = "";
        public double X { get; set; }
        public double Y { get; set; }
    }

    sealed class ObjDto
    {
        public string Type { get; set; } = "";
        public string Id { get; set; } = "";
        public string? Name { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        /// <summary>Affine matrix [m11, m12, m21, m22, m31, m32]; omitted if it is the identity.</summary>
        public float[]? Transform { get; set; }
        public string? Fill { get; set; }
        public string? Stroke { get; set; }
        public double? StrokeWidth { get; set; }
        public double? Radius { get; set; }
        public double[]? Dash { get; set; }
        public string? Cap { get; set; }
        public string? Join { get; set; }
        public double? Opacity { get; set; }
        public bool? Hidden { get; set; }
        public bool? Locked { get; set; }

        // path
        public string? D { get; set; }
        public string? NodeKinds { get; set; }
        // path, group, text: box of the contents before stretching onto (X, Y, Width, Height)
        public double[]? Source { get; set; }
        // group, clip
        public List<ObjDto>? Children { get; set; }
        // clip: the container shape (without id) and whether the contents follow it
        public ObjDto? Container { get; set; }
        public bool? LockContents { get; set; }
        // text
        public string? Text { get; set; }
        public string? FontFamily { get; set; }
        public double? FontSize { get; set; }
        public bool? Bold { get; set; }
        public bool? Italic { get; set; }
        public string? Align { get; set; }
        public TextOnPath? OnPath { get; set; }
        public double? LineHeight { get; set; }
        public double? WrapWidth { get; set; }
        public List<LineDto>? Lines { get; set; }
        // image: original file as base64 and size in pixels
        public string? Image { get; set; }
        public int? PixelWidth { get; set; }
        public int? PixelHeight { get; set; }
    }

    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // ---- Saving ---------------------------------------------------------------------------

    public static string Save(Document doc) => JsonSerializer.Serialize(new FileDto
    {
        NextId = doc.NextIdValue,
        Pages = doc.Pages.Select(p => new PageDto
        {
            Name = p.Name, Width = p.Width, Height = p.Height, Guides = p.Guides.Count == 0 ? null : p.Guides,
            Layers = p.Layers.Select(l => new LayerDto { Name = l.Name, Hidden = l.Visible ? null : true, Locked = l.Locked ? true : null, Objects = l.Objects.Select(ToDto).ToList() }).ToList(),
            ActiveLayer = p.Layers.IndexOf(p.ActiveLayer) is > 0 and var active ? active : null,
        }).ToList(),
    }, Options);

    static ObjDto ToDto(SceneObject o)
    {
        var dto = new ObjDto
        {
            Type = o.Type, Id = o.Id, Name = o.Name, X = o.X, Y = o.Y, Width = o.Width, Height = o.Height,
            Fill = o.Fill, Stroke = o.Stroke, StrokeWidth = o.StrokeWidth == 0 ? null : o.StrokeWidth,
            Radius = o is RectangleObject { CornerRadius: > 0 } rr ? rr.CornerRadius : null,
            Dash = o.StrokeDash, Cap = o.StrokeCap == "butt" ? null : o.StrokeCap, Join = o.StrokeJoin == "miter" ? null : o.StrokeJoin, Opacity = o.Opacity == 1 ? null : o.Opacity,
            Hidden = o.Hidden ? true : null, Locked = o.Locked ? true : null,
            Transform = o.Transform == Matrix3x2.Identity ? null : [o.Transform.M11, o.Transform.M12, o.Transform.M21, o.Transform.M22, o.Transform.M31, o.Transform.M32],
        };
        switch (o)
        {
            case PathObject p:
                dto.D = PathData.ToString(p.Segments, 6);
                dto.NodeKinds = p.NodeKinds;
                dto.Source = [p.Source.X, p.Source.Y, p.Source.Width, p.Source.Height];
                break;
            case ParentObject g:
                dto.Source = [g.Source.X, g.Source.Y, g.Source.Width, g.Source.Height];
                dto.Children = g.Children.Select(ToDto).ToList();
                if (g is ClipObject clip) (dto.Container, dto.LockContents) = (ToDto(clip.Shape), clip.LockContents ? null : false);
                break;
            case ImageObject im:
                (dto.Image, dto.PixelWidth, dto.PixelHeight) = (Convert.ToBase64String(im.Data), im.PixelWidth, im.PixelHeight);
                break;
            case TextObject t:
                (dto.Text, dto.FontFamily, dto.FontSize, dto.Bold, dto.Italic, dto.Align, dto.LineHeight, dto.WrapWidth) =
                    (t.Text, t.FontFamily, t.FontSize, t.Bold ? true : null, t.Italic ? true : null, t.Align, t.LineHeight, t.WrapWidth);
                dto.Source = [t.Source.X, t.Source.Y, t.Source.Width, t.Source.Height];
                dto.Lines = t.Lines.Select(l => new LineDto { Text = l.Text, X = l.X, Y = l.Y }).ToList();
                dto.OnPath = t.OnPath; // the glyphs on the path are recomputed on opening
                break;
        }
        return dto;
    }

    // ---- Copy and paste -----------------------------------------------------------------------

    /// <summary>Serializes objects (children included) for Copy/Duplicate; they are recreated with <see cref="ImportObjects"/>.</summary>
    public static string ExportObjects(IEnumerable<SceneObject> objects) => JsonSerializer.Serialize(objects.Select(ToDto).ToList(), Options);

    /// <summary>Recreates the objects of <see cref="ExportObjects"/> with new ids; names already in use become "name 2", "name 3"... (they must stay unique).</summary>
    internal static List<SceneObject> ImportObjects(string json, Document doc)
    {
        List<ObjDto> dtos;
        try { dtos = JsonSerializer.Deserialize<List<ObjDto>>(json, Options) ?? throw new JsonException("empty"); }
        catch (JsonException ex) { throw new CommandException($"Invalid object data: {ex.Message}"); }

        var ids = new HashSet<string>();
        var objs = dtos.Select(d => FromDto(d, ids)).ToList();
        var renamed = new Dictionary<string, string>();
        var taken = doc.AllObjects.Select(o => o.Name).OfType<string>().ToHashSet();
        foreach (var o in objs.SelectMany(Document.SelfAndDescendants))
        {
            var id = doc.NewId();
            renamed[o.Id] = id;
            o.Id = id;
            if (o.Name is not { } name || taken.Add(name)) continue;
            var stem = TrailingNumber().Replace(name, "");
            var n = 2;
            while (!taken.Add($"{stem} {n}")) n++;
            o.Name = $"{stem} {n}";
        }
        // A text on a path that copied its path too follows the copy.
        foreach (var t in objs.SelectMany(Document.SelfAndDescendants).OfType<TextObject>())
            if (t.OnPath is { } p && renamed.TryGetValue(p.PathId, out var newPath)) t.OnPath = p with { PathId = newPath };
        return objs;
    }

    // ---- Opening ------------------------------------------------------------------------------

    /// <summary>Reads a document; if the file is not valid it raises an error saying what is wrong.</summary>
    public static Document Load(string json)
    {
        FileDto dto;
        try { dto = JsonSerializer.Deserialize<FileDto>(json, Options) ?? throw new JsonException("empty file"); }
        catch (JsonException ex) { throw new CommandException($"The file is not a valid Quattromani Draw document: {ex.Message}"); }

        if (dto.Format != "quattromani") throw new CommandException("The file is not a Quattromani Draw document (missing \"format\": \"quattromani\").");
        if (dto.Version > CurrentVersion)
            throw new CommandException($"The file was created by a newer version of Quattromani Draw (format {dto.Version}, this one reads up to {CurrentVersion}).");
        if (dto.Pages.Count == 0) throw new CommandException("The file contains no pages.");

        var doc = new Document();
        doc.Pages.Clear();
        var ids = new HashSet<string>();
        foreach (var pd in dto.Pages)
        {
            if (!(pd.Width >= 1 && pd.Height >= 1 && pd.Width <= 100000 && pd.Height <= 100000))
                throw new CommandException($"Page '{pd.Name}': invalid size ({pd.Width} x {pd.Height}).");
            var page = new Page { Name = pd.Name, Width = pd.Width, Height = pd.Height };
            foreach (var g in pd.Guides ?? [])
            {
                if (g.Axis is not ("x" or "y") || !double.IsFinite(g.Position)) throw new CommandException($"Invalid guide ({g.Axis} = {g.Position}).");
                page.Guides.Add(g);
            }
            page.Layers.Clear();
            foreach (var ld in pd.Layers)
            {
                var layer = new Layer(ld.Name) { Visible = ld.Hidden != true, Locked = ld.Locked == true };
                if (page.Layers.Any(l => l.Name.Equals(layer.Name, StringComparison.OrdinalIgnoreCase)))
                    throw new CommandException($"The file has two layers with the same name ('{layer.Name}').");
                foreach (var od in ld.Objects) layer.Objects.Add(FromDto(od, ids));
                page.Layers.Add(layer);
            }
            if (page.Layers.Count == 0) page.Layers.Add(new Layer("Layer 1"));
            page.ActiveLayer = page.Layers[Math.Clamp(pd.ActiveLayer ?? 0, 0, page.Layers.Count - 1)];
            doc.Pages.Add(page);
        }

        // The id counter restarts beyond the highest one already used: new ids never collide.
        var max = ids.Select(i => IdNumber().Match(i)).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(0).Max();
        doc.NextIdValue = Math.Max(dto.NextId, max);
        return doc;
    }

    static TextOnPath? ValidOnPath(TextOnPath? p, string label)
    {
        if (p == null) return null;
        if (string.IsNullOrEmpty(p.PathId) || p.Align is not ("start" or "center" or "end") || !double.IsFinite(p.Offset) || !double.IsFinite(p.Distance))
            throw new CommandException($"Object {label}: invalid text on path.");
        return p;
    }

    [GeneratedRegex(@" \d+$")]
    private static partial Regex TrailingNumber();

    [GeneratedRegex(@"^o(\d+)$")]
    private static partial Regex IdNumber();

    static SceneObject FromDto(ObjDto d, HashSet<string> ids, bool container = false)
    {
        var label = string.IsNullOrEmpty(d.Id) ? $"({d.Type})" : d.Id;
        if (!container && (string.IsNullOrEmpty(d.Id) || !ids.Add(d.Id))) throw new CommandException($"Object {label}: missing or duplicate id.");
        if (!new[] { d.X, d.Y, d.Width, d.Height }.All(double.IsFinite)) throw new CommandException($"Object {label}: invalid geometry.");

        Box Src() => d.Source is { Length: 4 } s && s.All(double.IsFinite)
            ? new Box(s[0], s[1], s[2], s[3])
            : throw new CommandException($"Object {label}: missing 'source' box.");

        SceneObject obj;
        switch (d.Type)
        {
            case "rectangle":
                if (d.Radius is { } rad && !(double.IsFinite(rad) && rad >= 0)) throw new CommandException($"Object {label}: invalid 'radius'.");
                obj = new RectangleObject { CornerRadius = d.Radius ?? 0 };
                break;
            case "ellipse": obj = new EllipseObject(); break;
            case "image":
            {
                byte[] data;
                try { data = Convert.FromBase64String(d.Image ?? throw new CommandException($"Object {label}: missing 'image'.")); }
                catch (FormatException) { throw new CommandException($"Object {label}: 'image' is not valid base64."); }
                obj = new ImageObject { Data = data, PixelWidth = d.PixelWidth ?? 0, PixelHeight = d.PixelHeight ?? 0 };
                break;
            }
            case "path":
            {
                var segs = PathData.Parse(d.D ?? throw new CommandException($"Object {label}: missing 'd'."));
                obj = new PathObject { Segments = segs, Source = d.Source is { Length: 4 } ? Src() : PathData.Bounds(segs)!.Value, NodeKinds = d.NodeKinds };
                break;
            }
            case "group":
            {
                var g = new GroupObject { Source = Src() };
                foreach (var c in d.Children ?? []) g.Children.Add(FromDto(c, ids));
                obj = g;
                break;
            }
            case "clip":
            {
                var c = new ClipObject { Source = Src(), LockContents = d.LockContents ?? true };
                c.Shape = FromDto(d.Container ?? throw new CommandException($"Object {label}: missing 'container'."), ids, container: true);
                if (c.Shape is not (RectangleObject or EllipseObject or PathObject)) throw new CommandException($"Object {label}: the container must be a rectangle, ellipse or path.");
                foreach (var ch in d.Children ?? []) c.Children.Add(FromDto(ch, ids));
                obj = c;
                break;
            }
            case "text":
                obj = new TextObject
                {
                    Text = d.Text ?? "", FontFamily = d.FontFamily ?? "", FontSize = d.FontSize ?? 24, Bold = d.Bold ?? false, Italic = d.Italic ?? false,
                    Align = d.Align ?? "left", LineHeight = d.LineHeight ?? 1, WrapWidth = d.WrapWidth,
                    Source = Src(), Lines = (d.Lines ?? []).Select(l => new TextLine(l.Text, l.X, l.Y)).ToList(),
                    OnPath = ValidOnPath(d.OnPath, label),
                };
                break;
            default: throw new CommandException($"Object {label}: unknown type '{d.Type}' (rectangle, ellipse, image, path, group, clip, text).");
        }

        obj.Id = d.Id;
        obj.Name = d.Name;
        (obj.X, obj.Y, obj.Width, obj.Height) = (d.X, d.Y, d.Width, d.Height);
        obj.Fill = d.Fill is null ? null : Document.ParseColor(d.Fill, $"{label}.fill");
        obj.Stroke = d.Stroke is null ? null : Document.ParseColor(d.Stroke, $"{label}.stroke");
        obj.StrokeWidth = d.StrokeWidth ?? 0;
        (obj.Hidden, obj.Locked) = (d.Hidden == true, d.Locked == true);
        if (d.Dash is { } dash)
        {
            if (dash.Length is 0 or > 8 || !dash.All(v => double.IsFinite(v) && v >= 0) || dash.Sum() <= 0) throw new CommandException($"Object {label}: invalid 'dash'.");
            obj.StrokeDash = dash;
        }
        if (d.Cap != null) obj.StrokeCap = StrokeStyle.CheckCap(d.Cap);
        if (d.Join != null) obj.StrokeJoin = StrokeStyle.CheckJoin(d.Join);
        if (d.Opacity != null) obj.Opacity = StrokeStyle.CheckOpacity(d.Opacity.Value);
        if (d.Transform is { } t)
        {
            if (t.Length != 6 || !t.All(float.IsFinite)) throw new CommandException($"Object {label}: 'transform' must have 6 numbers.");
            obj.Transform = new Matrix3x2(t[0], t[1], t[2], t[3], t[4], t[5]);
        }
        return obj;
    }
}

/// <summary>Change-log entry that signals the replacement of the whole document (open, new): not an executable command.</summary>
public sealed class DocumentReset : Command
{
    /// <summary>"new" or "open".</summary>
    public string Reason { get; set; } = "";
    public string? File { get; set; }

    public override void Apply(Document doc) => throw new NotSupportedException();
    public override void Undo(Document doc) => throw new NotSupportedException();
}
