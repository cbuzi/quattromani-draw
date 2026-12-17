using System.ComponentModel;
using System.Numerics;
using System.Text.Json;
using Quattromani.Core;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Quattromani.Mcp;

[McpServerToolType]
public sealed class QuattromaniTools(IWorkspace workspace)
{
    const string DocParam = "Optional. Id of the document to act on (see list_documents). Default: the active document, the one in front of the user.";

    OpenDocument Doc(string? document) => Guard(() => workspace.Resolve(document));

    [McpServerTool(Name = "get_document", ReadOnly = true)]
    [Description("""
        Returns the active document (or the one given by `document`) as compact JSON: {"document":"d1","version":N,"page":{"width":W,"height":H,"guides":[{"axis":"x","position":100}]},"objects":[{id,name,type,bounds:[x,y,width,height],fill,stroke,strokeWidth}]}.
        All coordinates and sizes are document pixels (96 dpi, like CSS px); the page starts at (0,0) at the top-left and extends to (width,height) (A4 portrait = 793.7 x 1122.52). Objects may lie outside the page.
        type is "rectangle", "ellipse", "path", "text", "image", "group" or "clip" (Quattro-Clip). Images include `pixels` ([w,h] of the embedded bitmap; the data itself is never returned). Texts include `text`, `fontFamily`, `fontSize` (and bold/italic/align when set); their fill is the text color. Paths include `d` (SVG path data in page coordinates, absolute M/L/C/Z; very large paths report only `nodes` instead);
        groups include `children` (same structure, listed bottom to top). A clip has a `container` (the shape that clips, without id: same fields as an object) and `children` (the clipped contents; `lockContents`:false appears when they do not follow the container); its bounds are the container's.
        Style extras appear only when not default: `dash` ([dash,gap,...] px), `cap`, `join`, `opacity`. `bounds` is the axis-aligned box on the page (also for children of groups). Rotated objects also report `rotation` (degrees, clockwise) and `size` ([width,height] of the object itself, before rotation).
        With more than one layer (or a hidden/locked one) the result also has `layers` ([{name,visible?,locked?,active?}] from bottom to top) and each top-level object has `layer`; objects with their own flag report `hidden`/`locked`.
        Objects are listed bottom to top across layers (the last one is drawn on top). Bounds are in document pixels, y grows downward.
        Call this before editing to learn ids and names, and remember `version` to call get_changes later.
        If get_changes ever reports a change of kind "reset" (document.reset), the whole document was replaced (file opened or new): call get_document again.
        """)]
    public string GetDocument([Description(DocParam)] string? document = null)
    {
        var doc = Doc(document);
        return doc.Bus.Read(d => JsonSerializer.Serialize(new
    {
        document = doc.Id,
        version = d.Version,
        page = new { width = Math.Round(d.Pages[0].Width, 2), height = Math.Round(d.Pages[0].Height, 2), guides = d.Pages[0].Guides.Count == 0 ? null : d.Pages[0].Guides.Select(g => new { axis = g.Axis, position = Math.Round(g.Position, 2) }).ToList() },
        layers = d.Pages[0].Layers.Count == 1 && d.Pages[0].Layers[0] is { Visible: true, Locked: false } ? null
            : d.Pages[0].Layers.Select(l => new { name = l.Name, visible = l.Visible ? null : (bool?)false, locked = l.Locked ? true : (bool?)null, active = l == d.Pages[0].ActiveLayer ? true : (bool?)null }).ToList(),
        objects = d.Pages[0].Layers.SelectMany(l => l.Objects.Select(o => Describe(o, Matrix3x2.Identity) with { Layer = d.Pages[0].Layers.Count > 1 ? l.Name : null })).ToList(),
    }, Json.Options));
    }

    sealed record ObjInfo(string? Id, string? Name, string Type, double[] Bounds, double? Rotation, double[]? Size,
        string? Fill, string? Stroke, double? StrokeWidth, string? D, List<ObjInfo>? Children, int? Nodes,
        int[]? Pixels = null, string? Text = null, string? FontFamily = null, double? FontSize = null, bool? Bold = null, bool? Italic = null, string? Align = null, object? OnPath = null,
        string? Layer = null, bool? Hidden = null, bool? Locked = null,
        double[]? Dash = null, string? Cap = null, string? Join = null, double? Opacity = null, double? Radius = null, ObjInfo? Container = null, bool? LockContents = null);

    // `parent` brings us from the container's (group's) space to page space.
    // A traced path can have thousands of nodes: beyond this threshold get_document does not report `d` (only `nodes`).
    const int MaxPathSegments = 1500;

    static ObjInfo Describe(SceneObject o, Matrix3x2 parent)
    {
        var world = o.Transform * parent;
        var b = SceneObject.BoundsOf(o.X, o.Y, o.Width, o.Height, world);
        var rotation = Math.Atan2(world.M12, world.M11) * 180 / Math.PI;
        var rotated = Math.Abs(rotation) > 0.005;
        static double R(double v) => Math.Round(v, 2);
        return new ObjInfo(o.Id == "" ? null : o.Id, o.Name, o.Type, [R(b.X), R(b.Y), R(b.Width), R(b.Height)],
            rotated ? R(rotation) : null, rotated ? [R(o.Width), R(o.Height)] : null,
            o.Fill, o.Stroke, o.StrokeWidth == 0 ? null : o.StrokeWidth,
            o is PathObject { Segments.Count: <= MaxPathSegments } p ? PathData.ToString(PathData.Transform(p.Segments, p.Fit * world)) : null,
            o is ParentObject g ? g.Children.Select(c => Describe(c, g.ChildSpace * parent)).ToList() : null,
            o is PathObject { Segments.Count: > MaxPathSegments } big ? big.Segments.Count : null,
            o is ImageObject im ? [im.PixelWidth, im.PixelHeight] : null,
            (o as TextObject)?.Text, (o as TextObject)?.FontFamily, (o as TextObject)?.FontSize,
            o is TextObject { Bold: true } ? true : null, o is TextObject { Italic: true } ? true : null, (o as TextObject)?.Align, (o as TextObject)?.OnPath is { } op ? new { path = op.PathId, offset = op.Offset == 0 ? null : (double?)R(op.Offset), align = op.Align == "start" ? null : op.Align, distance = op.Distance == 0 ? null : (double?)R(op.Distance), reverse = op.Reverse ? true : (bool?)null } : null,
            Hidden: o.Hidden ? true : null, Locked: o.Locked ? true : null,
            Dash: o.StrokeDash?.Select(R).ToArray(), Cap: o.StrokeCap == "butt" ? null : o.StrokeCap, Join: o.StrokeJoin == "miter" ? null : o.StrokeJoin, Opacity: o.Opacity == 1 ? null : R(o.Opacity),
            Radius: o is RectangleObject { CornerRadius: > 0 } rr ? R(rr.EffectiveRadius) : null,
            Container: o is ClipObject clip ? Describe(clip.Shape, clip.Fit * world) : null, LockContents: o is ClipObject { LockContents: false } ? false : null);
    }

    // Some models send `commands` badly: as a string that holds the array, as a single command object, or wrapped in {"commands":[...]}.
    // Those are accepted; anything else gets an error that says what was received and shows a working call.
    static JsonElement AsCommandArray(JsonElement commands, string? who)
    {
        const string Example = "[{\"cmd\":\"shape.create\",\"type\":\"rectangle\",\"x\":10,\"y\":10,\"width\":100,\"height\":60,\"fill\":\"#FFC800\"}]";
        var value = commands;
        // A string containing JSON (maybe inside a markdown code fence).
        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString()!.Trim();
            if (text.StartsWith("```")) text = text.Trim('`').Trim().Replace("json\n", "", StringComparison.OrdinalIgnoreCase).Trim();
            try { value = JsonDocument.Parse(text).RootElement.Clone(); }
            catch (JsonException) { /* reported below */ }
        }
        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("commands", out var inner) && inner.ValueKind is JsonValueKind.Array or JsonValueKind.String)
            return AsCommandArray(inner, who);
        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("cmd", out _))
            return JsonSerializer.SerializeToElement(new[] { value }); // a single command
        if (value.ValueKind == JsonValueKind.Array) return value;

        var received = commands.ValueKind == JsonValueKind.String ? $"a string that is not valid JSON ({Shorten(commands.GetString()!)})" : $"{commands.ValueKind.ToString().ToLowerInvariant()} ({Shorten(commands.ToString())})";
        Console.Error.WriteLine($"[mcp] execute{(who is null ? "" : " from " + who)}: 'commands' was {received}");
        throw new McpException($"'commands' must be a JSON array of command objects, but I received {received}. Pass the array itself (not a quoted string). Working example: {Example}");
    }

    static string Shorten(string s) => s.Length <= 80 ? s.Replace('\n', ' ') : s[..80].Replace('\n', ' ') + "…";

    [McpServerTool(Name = "execute")]
    [Description("""
        Applies a batch of commands to the document as ONE undoable step, all-or-nothing: if any command fails, nothing changes.
        `commands` is a JSON array. Returns {"version":N,"created":[ids]}.
        Commands:
          {"cmd":"shape.create","type":"rectangle"|"ellipse","name":"sun","x":10,"y":10,"width":100,"height":60,"fill":"#FFC800","stroke":"#000000","strokeWidth":2}   (every shape.create and svg.import accepts "layer":"name" to choose the layer; without it the object goes to the active layer, and creating into a hidden or locked layer fails)
          {"cmd":"shape.create","type":"path","name":"roof","d":"M 0 60 L 50 0 L 100 60 Z","fill":"#B91C1C"}   (a path takes its position from `d`: omit x/y/width/height; with neither fill nor stroke it gets a black stroke)
          {"cmd":"shape.create","type":"image","name":"sketch","src":"/Users/me/sketch.png","x":0,"y":0,"width":400}   (embeds a bitmap: PNG, JPEG, GIF, WebP or BMP; `src` = absolute file path or "data:image/png;base64,..."; omit width and height for the native size, give only one to keep the proportions; accepts rel; fill = background under transparent parts, stroke = frame. Handy as a reference to trace over: place it, call render, then draw vector shapes on top. Images move/resize/rotate/group/align like any object but cannot become paths or enter shape.boolean)
          {"cmd":"image.trace","target":"sketch","threshold":128,"smooth":1,"fill":"#000000","keepOriginal":true}   (vectorizes an imported image in black and white: dark pixels become ONE path with holes, drawn right above the image with the same position; returns the path id in `created`. threshold 1-255 = brightness below which a pixel is filled (default 128); "invert":true fills the light pixels instead; minArea = specks smaller than this many image pixels are ignored (default 4); smooth 0.2-5 = curve tolerance in image pixels, higher = fewer nodes and softer lines (default 1); keepOriginal:false removes the image. Transparent pixels count as empty. Good for line art, logos and sketches; photos give huge paths. Render to check, retry with another threshold if it is too thick or too thin)
          {"cmd":"svg.import","src":"/Users/me/logo.svg","name":"logo","x":20,"y":20,"width":200}   (imports an SVG file, or inline markup with "svg":"<svg ...>", as ONE group: shapes, paths, groups, text, embedded images, gradients, <use> and class-based CSS are kept as editable objects; a clip-path made of a single rectangle, ellipse or path becomes a Quattro-Clip; other clip-paths, masks, filters and evenodd fills are not supported and reported in `notes` in the result. x,y,width,height give the position and size of the artwork's bounding box (give only width or only height to keep the proportions); omit them to keep the SVG's own coordinates and size; accepts rel. Returns the group id in `created`. Great for icons and logos: import, then render to check)
          STROKE STYLE and OPACITY (in shape.create and object.style): "dash":"solid"|"dashed"|"dotted"|"dashdot" (scaled to the stroke width) or numbers in px like "8 4" / "8 4 2 4"; "cap":"butt"|"round"|"square"; "join":"miter"|"round"|"bevel"; "opacity":0..1 for the whole object (on a group: its content together). Example: {"cmd":"object.style","targets":["road"],"stroke":"#FFFFFF","strokeWidth":3,"dash":"dashed","cap":"round","opacity":0.8}
          {"cmd":"shape.create","type":"line","x":10,"y":10,"width":200,"height":-50,"stroke":"#000000","strokeWidth":3}   (a line from (x,y) to (x+width,y+height); width/height may be negative; it is a path)
          {"cmd":"shape.create","type":"polygon","sides":6,"x":10,"y":10,"width":100,"height":90,"fill":"#22C55E"}   (regular polygon with `sides` 3-100, first vertex at the top, stretched to fill the box; it is a path)
          {"cmd":"shape.create","type":"star","points":5,"innerRatio":0.5,"x":10,"y":10,"width":100,"height":96,"fill":"#FACC15"}   (star with `points` 3-100; innerRatio = inner radius / outer radius, 0.05-0.95; it is a path)
          {"cmd":"object.flip","targets":["wing"],"axis":"x","together":false}   (mirror left-right with "x" or top-bottom with "y", each object around its own center; "together":true mirrors them around the center of their joint box)
          {"cmd":"rect.corner","targets":["card"],"radius":12}   (corner radius in px of rectangles; also "cornerRadius":12 in shape.create for a rectangle; 0 = square; limited to half the shorter side)
          {"cmd":"layer.add","name":"sketch","above":"Layer 1","activate":true}   (new layer, on top unless `above` names a layer; by default it becomes the ACTIVE layer, where new objects go when shape.create has no "layer")
          {"cmd":"layer.set","layer":"sketch","name":"reference","visible":false,"locked":true,"active":true}   (any subset of fields; a hidden layer is not drawn, rendered or exported; a locked layer and everything in it refuses edits until unlocked)
          {"cmd":"layer.order","layer":"sketch","action":"front"}   (front, back, up, down: higher layers cover lower ones)   {"cmd":"layer.delete","layer":"sketch"}   (deletes the layer WITH its objects; the last layer cannot be deleted)
          {"cmd":"object.toLayer","targets":["o3"],"layer":"sketch"}   (moves objects to the top of another layer, also out of a group, keeping them where they are)
          {"cmd":"object.state","targets":["o3"],"hidden":true,"locked":true}   (hide/show and lock/unlock single objects; a locked object, or one in a locked group/layer, makes any command that edits it fail with an explanatory error)
          {"cmd":"page.set","preset":"A4","orientation":"landscape"}   (page size: preset A0-A8, B4-B6, Letter, Legal, Tabloid, Executive, HD, FullHD, Square; or {"cmd":"page.set","width":210,"height":297,"unit":"mm"} with unit px|mm|cm|in|pt (default px); or only "orientation")
          {"cmd":"object.rename","target":"o3","name":"sun"}   (names like "o12" are reserved for ids; an empty name removes the name)
          {"cmd":"object.order","targets":["sun"],"action":"front"}   (stacking order: front, back, forward, backward; or "above":"sky" / "below":"sky" to sit right above/below another object; objects in the same layer/group; several targets keep their relative order)
          {"cmd":"object.align","targets":["a","b","c"],"x":"center","y":"middle"}   (aligns each object to the selection's box; x: left|center|right, y: top|middle|bottom, either or both; "to":"page" or "to":"<object>" changes the reference; a single object aligns to the page)
          {"cmd":"object.distribute","targets":["a","b","c"],"axis":"x"}   (equal gaps between 3+ objects, first and last stay; "mode":"centers" for equally spaced centers; "gap":20 for an explicit gap starting from the first object)
          {"cmd":"object.move","targets":["o1"],"dx":50,"dy":-20}
          {"cmd":"object.place","targets":["sun"],"rel":{"inside":"sky","anchor":"top-right","margin":20}}   (moves existing objects relative to another one; several targets move together as one block)
          {"cmd":"object.style","targets":["sun"],"fill":"#FF0000","stroke":"none","strokeWidth":1}   (omitted fields stay unchanged)
          {"cmd":"object.resize","targets":["sun"],"width":120,"height":120,"anchor":"center"}   (anchor = the point that stays fixed; default "top-left"; omit width or height to keep it)
          {"cmd":"object.rotate","targets":["sun"],"degrees":45}   (added to the current rotation, clockwise, around the object's center)
          {"cmd":"object.duplicate","targets":["sun"],"dx":120,"dy":0}   (copies with new ids, right above the originals; dx/dy default 20; a name "logo" becomes "logo 2", "logo 3"...; returns the new ids in `created`)
          {"cmd":"object.group","targets":["roof","wall"],"name":"house"}   (same layer/group only; returns the group id in `created`)
          {"cmd":"object.ungroup","targets":["house"]}   (children keep their look and position)
          {"cmd":"clip.create","container":"frame","contents":["photo","logo"],"name":"card"}   (Quattro-Clip: puts the contents inside the shape `frame` (rectangle, ellipse or path, same level), so they are only visible within it. The frame becomes a type "clip" object that keeps its id and name (or takes `name`), at the frame's z-position; contents keep their place. If `frame` is already a clip the contents are added to it. Moving/resizing/rotating the clip moves its contents too; object.style on a clip changes the container (opacity applies to the whole clip). Edit a content with its own id: it can still be moved, restyled or deleted inside the clip; object.move of a content is in the clip's space)
          {"cmd":"clip.release","targets":["card"]}   (dissolves the clip: the container is a normal shape again, under its contents, everything stays in place)
          {"cmd":"clip.set","target":"card","lockContents":false}   (false: moving/resizing the clip moves only the container and the contents stay put, e.g. to slide a photo inside a frame; true = default; nothing moves when toggling)
          {"cmd":"shape.boolean","op":"weld","targets":["a","b"],"name":"merged"}   (op: weld = union; intersect; subtract = the lowest object minus all the others; trim = like subtract but the cutting objects stay)
          {"cmd":"path.set","target":"roof","d":"M 0 60 L 50 -10 L 100 60 Z"}   (replaces the geometry of a top-level path with new SVG data in page coordinates, i.e. what get_document reports in `d`; use it to move/add/remove nodes or reshape curves; accumulated move/rotation is baked into the data)
          {"cmd":"shape.toPath","targets":["sun"]}   (turns rectangles/ellipses into paths, keeping id, name, style and rotation, so they can be reshaped with path.set)
          {"cmd":"shape.create","type":"text","name":"title","text":"Hello\nworld","fontFamily":"Helvetica Neue","fontSize":32,"bold":true,"align":"center","fill":"#111827","x":20,"y":20}   (text: '\n' = new line; with `width` the text wraps at that width, otherwise it is one line per '\n'; height is computed; accepts rel too)
          {"cmd":"text.set","targets":["title"],"text":"Goodbye","fontSize":40,"italic":true}   (change content and/or style; omitted fields stay; width 0 removes wrapping)
          {"cmd":"text.onPath","targets":["title"],"path":"arc","align":"center","distance":6}   (the text follows a path, rectangle or ellipse: glyphs run along it, rotated to its direction. offset = px along the path from the anchor, align "start"|"center"|"end" = where along the path the text is anchored, distance = px away from the path on the upper side of the direction of travel (negative = other side), "reverse":true runs the path backwards (e.g. to read along the bottom of a circle). Omitted fields keep their value. {"cmd":"text.onPath","targets":["title"],"detach":true} makes it horizontal again. The text follows the path when it moves or is edited; get_document shows it under onPath. Create the text with shape.create first (same batch is fine). To make it bigger or smaller change fontSize with text.set; shape.toPath turns it into plain curves)
          {"cmd":"object.delete","targets":["o1"]}
        GUIDES (alignment lines the user can snap to; listed in get_document under page.guides, not drawn in exports):
          {"cmd":"guide.add","axis":"x","position":100}   (axis "x" = vertical line at x=100, "y" = horizontal line)
          {"cmd":"guide.move","axis":"x","from":100,"to":150}
          {"cmd":"guide.delete","axis":"x","position":150}   (without "axis" it deletes every guide)
        Fonts: if you omit fontFamily a default is used; call list_fonts for the families installed on this computer (an unknown font gives an error listing some). Text can be moved, resized (stretches it), rotated, grouped and positioned with rel like any object; shape.toPath turns text into editable curves (needed for shape.boolean).
        shape.boolean works on rectangles, ellipses and paths on the same level (ungroup groups first), needs 2+ targets and returns the new path id in `created`.
        The result is a path with the style of the lowest object (in z-order); curves are flattened into short segments. Add "keepOriginals":true to keep the source objects.
        RELATIVE POSITIONING: instead of x/y, shape.create accepts "rel" (and object.place takes it too), so you do not have to compute coordinates:
          "rel":{"inside":"sky","anchor":"top-right","margin":20}   inside `sky`, the object's top-right corner 20 units from the sky's top-right corner
          "rel":{"rightOf":"house","margin":10}   to the right of `house`, 10 units apart, vertically centered (also leftOf, above, below)
          "rel":{"below":"title","anchor":"top-left","refAnchor":"bottom-left"}   left edges aligned, directly under `title`
          "rel":{"alignTo":"box","anchor":"center"}   same anchor point on both (default center): centers, or "left" aligns left edges and centers vertically
        Give exactly ONE of inside/rightOf/leftOf/above/below/alignTo (an id or name that already exists, even created earlier in the same batch).
        `anchor` is the point of the NEW object, `refAnchor` the point of the reference it attaches to. Anchors: top-left, top, top-right, left, center, right, bottom-left, bottom, bottom-right.
        `margin` is the inset for inside/alignTo and the gap for rightOf/leftOf/above/below. With rel, omit x and y (width/height are still needed for rectangles and ellipses).
        Path data `d` is SVG syntax: M L H V C S Q T A Z, absolute (uppercase) or relative (lowercase), e.g. "M 10 10 h 80 v 50 h -80 z" or a circle "M 0 50 A 50 50 0 1 1 100 50 A 50 50 0 1 1 0 50 Z".
        Styling a group (object.style) applies to every shape inside it; moving, resizing and rotating a group transforms it as a whole.
        `targets` are object ids ("o1") or names ("sun"). Colors are "#RRGGBB", "#RRGGBBAA" or "none".
        GRADIENTS: `fill` and `stroke` (in shape.create and object.style) also accept CSS-style gradients over the object's own box, e.g.
          "linear-gradient(90deg, #FF0000, #0000FF)"   angle in degrees: 0 = bottom-to-top, 90 = left-to-right, 180 = top-to-bottom (the default); also "to right", "to bottom right"...
          "linear-gradient(180deg, #87CEEB 0%, #FFFFFF 70%, #4ADE80 100%)"   any number of colors, optional % positions (missing ones are spread evenly)
          "radial-gradient(#FFFFFF, #000000)"   from the center out to the farthest corner; optional shape/center: "radial-gradient(circle at 30% 40%, #FFF3B0, #F59E0B)"
          "linear-gradient(90deg, #FF000080, #FF000000)"   colors may carry alpha (#RRGGBBAA) for fades
          "linear-gradient(from 10% 20% to 90% 80%, #FDE68A, #F59E0B)"   explicit start and end points (percentages of the object's box, may go outside 0-100%) instead of an angle
          "radial-gradient(ellipse 35% 55% at 30% 40%, #FFFFFF, #F472B6 60%, #831843)"   explicit radii (% of width, height) and center
        PATTERNS: `fill` and `stroke` also accept two-color repeating patterns, anchored to the object's top-left corner:
          "pattern(stripes, #DC2626, #FEF2F2, 10)"   kind (stripes, dots, checker, grid), pattern color, background color (#RRGGBB00 = transparent), size in document units, optional rotation: "pattern(dots, #1E3A8A, #DBEAFE, 12, 30)"
        The gradient or pattern is stored (and returned by get_document) in canonical form with explicit values.
        `name` is optional but recommended on creation: it lets you address the object later without looking up its id.
        Example: [{"cmd":"shape.create","type":"rectangle","name":"sky","x":0,"y":0,"width":400,"height":200,"fill":"#87CEEB"},
                  {"cmd":"shape.create","type":"ellipse","name":"sun","x":300,"y":20,"width":60,"height":60,"fill":"#FFC800"}]
        """)]
    public string Execute(
        [Description("JSON array of command objects (see tool description). Pass a real array, not a quoted string.")] JsonElement commands,
        McpServer server,
        [Description("Optional. Your agent name; if omitted it is taken from the MCP client (e.g. \"claude-code\"). Recorded as author \"llm:<name>\".")] string? agent = null,
        [Description(DocParam)] string? document = null)
    {
        var bus = Doc(document).Bus;
        commands = AsCommandArray(commands, agent ?? server.ClientInfo?.Name);

        var parsed = new List<Command>();
        var i = 0;
        foreach (var el in commands.EnumerateArray())
        {
            try { parsed.Add(el.Deserialize<Command>(Json.Options) ?? throw new JsonException("null command")); }
            catch (JsonException ex)
            {
                throw new McpException($"commands[{i}] is invalid: {ex.Message} Valid commands: shape.create, object.move, object.style, object.resize, object.rotate, object.group, object.ungroup, clip.create, clip.release, clip.set, object.duplicate, shape.boolean, path.set, shape.toPath, rect.corner, object.flip, image.trace, svg.import, layer.add, layer.set, layer.delete, layer.order, object.toLayer, object.state, object.place, text.set, text.onPath, page.set, object.rename, object.order, object.align, object.distribute, object.delete, guide.add, guide.move, guide.delete; each needs a \"cmd\" field.");
            }
            i++;
        }

        try
        {
            var r = bus.Execute(parsed, "llm:" + (string.IsNullOrWhiteSpace(agent) ? server.ClientInfo?.Name ?? "agent" : agent.Trim()));
            var notes = parsed.OfType<ImportSvg>().SelectMany(c => c.Notes ?? []).Distinct().ToList();
            return JsonSerializer.Serialize(new { version = r.Version, created = r.CreatedIds, notes = notes.Count == 0 ? null : notes }, Json.Options);
        }
        catch (CommandException ex)
        {
            throw new McpException($"{ex.Message} (the whole batch was rolled back; nothing changed)");
        }
    }

    // Absolute path with the right extension: the agent must not be able to write files of other types.
    static string CheckPath(string path, string extension, bool mustExist)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new McpException($"'path' must be an absolute path ending in {extension}, e.g. \"/Users/me/drawing{extension}\".");
        if (!path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new McpException($"The file must have the {extension} extension.");
        if (mustExist && !File.Exists(path)) throw new McpException($"File not found: {path}");
        if (!mustExist && !Directory.Exists(Path.GetDirectoryName(path))) throw new McpException($"The folder does not exist: {Path.GetDirectoryName(path)}");
        return path;
    }

    static T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (CommandException ex) { throw new McpException(ex.Message); }
    }

    [McpServerTool(Name = "save_document")]
    [Description("""
        Saves the document as an .quattromani file (JSON). Without `path` it saves over the file currently open; for a document that was never saved `path` is required.
        `path` must be absolute and end in .quattromani. An existing file other than the current one is not overwritten unless `overwrite` is true (use it only if the user asked for that).
        Returns {"path":"...","version":N}.
        """)]
    public string SaveDocument(
        [Description("Absolute path ending in .quattromani. Omit to save the current file.")] string? path = null,
        [Description("Allow replacing an existing file that is not the one currently open.")] bool overwrite = false,
        [Description(DocParam)] string? document = null)
    {
        var doc = Doc(document);
        var (bus, files) = (doc.Bus, doc.Files);
        if (path != null)
        {
            CheckPath(path, DocumentFile.Extension, mustExist: false);
            if (File.Exists(path) && !overwrite && !string.Equals(path, files.CurrentPath, StringComparison.Ordinal))
                throw new McpException($"{path} already exists. Choose another name, or pass overwrite=true only if the user asked to replace it.");
        }
        var saved = Guard(() => files.Save(path));
        return JsonSerializer.Serialize(new { path = saved, version = bus.Version }, Json.Options);
    }

    [McpServerTool(Name = "open_document")]
    [Description("""
        Opens an .quattromani file (absolute path) in a new tab and makes it the active document; the user's other documents stay open and untouched (if the active one is a new, never edited document, the file takes its place;
        if the file is already open, its tab is brought to the front). Returns the same JSON as get_document (with the new document's id) so you can continue right away.
        """)]
    public string OpenDocument([Description("Absolute path of an existing .quattromani file.")] string path)
    {
        CheckPath(path, DocumentFile.Extension, mustExist: true);
        return GetDocument(Guard(() => workspace.Open(path)).Id);
    }

    [McpServerTool(Name = "new_document")]
    [Description("Opens a new empty document (A4 portrait; use page.set to change the size) in a new tab and makes it the active document. The user's other documents stay open and untouched. Returns the same JSON as get_document.")]
    public string NewDocument() => GetDocument(Guard(workspace.New).Id);

    [McpServerTool(Name = "list_documents", ReadOnly = true)]
    [Description("""
        Lists the documents open in the app (one tab each): {"active":"d2","documents":[{"id":"d1","name":"logo.quattromani","path":"/abs/logo.quattromani","modified":true},{"id":"d2","name":"Untitled"}]}.
        `path` is missing for a document never saved; `modified` appears when it has unsaved changes. Every other tool acts on the active document unless you pass `document` with one of these ids.
        The user can switch tabs at any time, so when you work on a specific document pass its id instead of relying on the active one.
        """)]
    public string ListDocuments()
    {
        var docs = workspace.List();
        return JsonSerializer.Serialize(new
        {
            active = docs.FirstOrDefault(d => d.Active)?.Id,
            documents = docs.Select(d => new { id = d.Id, name = d.Name, path = d.FilePath, modified = d.Modified ? true : (bool?)null }).ToList(),
        }, Json.Options);
    }

    [McpServerTool(Name = "activate_document")]
    [Description("Brings a document to the front (selects its tab) so that the user sees it and the tools act on it by default. Not an edit. Returns the same JSON as list_documents.")]
    public string ActivateDocument([Description("Id of the document, from list_documents.")] string document)
    {
        Guard(() => workspace.Activate(document));
        return ListDocuments();
    }

    [McpServerTool(Name = "export_pdf")]
    [Description("""
        Exports the page as a vector PDF (text, curves, gradients and patterns stay vector; the PDF page has the real size of the document page, e.g. A4).
        `path` must be absolute and end in .pdf; an existing file is replaced only if `overwrite` is true. Returns {"path":"..."}.
        """)]
    public string ExportPdf(
        [Description("Absolute path ending in .pdf.")] string path,
        [Description("Replace the file if it already exists.")] bool overwrite = false,
        [Description("Bitmap quality: 101 = lossless (default, larger file), 1-100 = JPEG quality (90 = high, 70 = compact).")] int imageQuality = 101,
        [Description(DocParam)] string? document = null)
    {
        var files = Doc(document).Files;
        CheckPath(path, ".pdf", mustExist: false);
        if (File.Exists(path) && !overwrite)
            throw new McpException($"{path} already exists. Choose another name, or pass overwrite=true only if the user asked to replace it.");
        Guard(() => { files.ExportPdf(path, imageQuality); return 0; });
        return JsonSerializer.Serialize(new { path }, Json.Options);
    }

    [McpServerTool(Name = "export_svg")]
    [Description("""
        Exports the page as an SVG file that other programs (browsers, Inkscape, Figma, Illustrator) open: rectangles, ellipses and paths stay shapes, text stays text,
        gradients and patterns are written as SVG gradients and patterns, images are embedded. The viewBox is the page in document pixels.
        `path` must be absolute and end in .svg; an existing file is replaced only if `overwrite` is true. Returns {"path":"..."}.
        """)]
    public string ExportSvg(
        [Description("Absolute path ending in .svg.")] string path,
        [Description("Replace the file if it already exists.")] bool overwrite = false,
        [Description(DocParam)] string? document = null)
    {
        var files = Doc(document).Files;
        CheckPath(path, SvgFile.Extension, mustExist: false);
        if (File.Exists(path) && !overwrite)
            throw new McpException($"{path} already exists. Choose another name, or pass overwrite=true only if the user asked to replace it.");
        Guard(() => { files.ExportSvg(path); return 0; });
        return JsonSerializer.Serialize(new { path }, Json.Options);
    }

    [McpServerTool(Name = "export_png")]
    [Description("""
        Exports the page (and only the page: content outside it is cut) as a PNG file, for sharing or use in other programs. To LOOK at your drawing use `render` instead.
        `scale` = pixels per document unit (1 = 96 dpi, the page's own size; 2 = twice as sharp; A4 at 3.125 is about 300 dpi); the longest side may not exceed 8192 px.
        `background` = "#RRGGBB", "#RRGGBBAA" or "transparent" (default transparent).
        `path` must be absolute and end in .png; an existing file is replaced only if `overwrite` is true. Returns {"path":"...","width":W,"height":H} in pixels.
        """)]
    public string ExportPng(
        [Description("Absolute path ending in .png.")] string path,
        [Description("Pixels per document unit, default 1.")] double scale = 1,
        [Description("\"#RRGGBB\", \"#RRGGBBAA\" or \"transparent\" (default).")] string? background = null,
        [Description("Replace the file if it already exists.")] bool overwrite = false,
        [Description(DocParam)] string? document = null)
    {
        var files = Doc(document).Files;
        CheckPath(path, ".png", mustExist: false);
        if (File.Exists(path) && !overwrite)
            throw new McpException($"{path} already exists. Choose another name, or pass overwrite=true only if the user asked to replace it.");
        if (background is not (null or "transparent") && !System.Text.RegularExpressions.Regex.IsMatch(background, "^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$"))
            throw new McpException("'background' must be \"#RRGGBB\", \"#RRGGBBAA\" or \"transparent\".");
        var (width, height) = Guard(() => files.ExportPng(path, scale, background));
        return JsonSerializer.Serialize(new { path, width, height }, Json.Options);
    }

    [McpServerTool(Name = "list_fonts", ReadOnly = true)]
    [Description("""
        Lists the font families installed on the computer running Quattromani Draw, to use as `fontFamily` in text commands.
        Returns {"default":"<family used when fontFamily is omitted>","families":[...]}. Optional `filter` keeps only the names containing that text (case-insensitive).
        """)]
    public string ListFonts([Description("Only families whose name contains this text.")] string? filter = null, [Description(DocParam)] string? document = null)
    {
        var engine = Doc(document).Bus.Document.TextEngine ?? throw new McpException("The font engine is not available.");
        var families = engine.Families.Where(f => string.IsNullOrEmpty(filter) || f.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        return JsonSerializer.Serialize(new { @default = engine.DefaultFamily, families }, Json.Options);
    }

    [McpServerTool(Name = "render", ReadOnly = true)]
    [Description("""
        Renders the document (or a part of it) as a PNG image so you can check the result visually. Call it after drawing to verify what you made.
        Optional arguments: `area` = [x, y, width, height] in document units to zoom into a region (default: all the content with a small margin);
        `maxSize` = longest side in pixels (default 800, max 2048); `background` = "#RRGGBB", "#RRGGBBAA" or "transparent" (default white);
        `labels` = true writes each top-level object's id and name on the image, handy to match what you see with ids for later commands.
        `page` = false hides the thin outline of the page that is drawn by default. Without `area` the image shows the whole page plus any content outside it.
        Returns a short text with the area shown and the scale, then the image. Selection and editing handles are not drawn.
        """)]
    public IEnumerable<ContentBlock> Render(
        [Description("[x, y, width, height] in document units. Omit to render all the content.")] double[]? area = null,
        [Description("Longest side in pixels, 64..2048.")] int maxSize = 800,
        [Description("\"#RRGGBB\", \"#RRGGBBAA\" or \"transparent\".")] string? background = null,
        [Description("Write object ids and names on the image.")] bool labels = false,
        [Description("Draw the outline of the page (default true).")] bool page = true,
        [Description(DocParam)] string? document = null)
    {
        var renderer = Doc(document).Renderer;
        Box? box = null;
        if (area != null)
        {
            if (area.Length != 4 || area[2] <= 0 || area[3] <= 0 || area.Any(v => !double.IsFinite(v)))
                throw new McpException("'area' must be [x, y, width, height] with width and height > 0, e.g. [0, 0, 400, 300].");
            box = new(area[0], area[1], area[2], area[3]);
        }
        if (maxSize is < 64 or > 2048) throw new McpException("'maxSize' must be between 64 and 2048.");
        if (background is not (null or "transparent") && !System.Text.RegularExpressions.Regex.IsMatch(background, "^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$"))
            throw new McpException("'background' must be \"#RRGGBB\", \"#RRGGBBAA\" or \"transparent\".");

        var img = renderer.Render(box, maxSize, background, labels, page);
        var a = img.Area;
        return
        [
            new TextContentBlock { Text = FormattableString.Invariant($"{img.PixelWidth}x{img.PixelHeight}px showing area [{a.X:0.##}, {a.Y:0.##}, {a.Width:0.##}, {a.Height:0.##}] (1 pixel = {a.Width / img.PixelWidth:0.###} document units)") },
            ImageContentBlock.FromBytes(img.Png, "image/png"),
        ];
    }

    [McpServerTool(Name = "get_selection", ReadOnly = true)]
    [Description("""
        Returns the objects the user has currently selected on the canvas: {"selection":[{"id":"o1","name":"sole"}]} (empty when nothing is selected).
        Use it to understand what "this", "these" or "the selected shape" refers to in the user's request.
        """)]
    public string GetSelection([Description(DocParam)] string? document = null)
    {
        var doc = Doc(document);
        var (bus, selection) = (doc.Bus, doc.Selection);
        // The selection is requested from the UI thread before taking the document lock: while holding it, the UI thread (which waits for the same lock to draw) and this one would block each other.
        var ids = selection.Get();
        var items = bus.Read(d => ids.Select(id => d.Objects.FirstOrDefault(o => o.Id == id)).OfType<SceneObject>().Select(o => new { id = o.Id, name = o.Name }).ToList());
        return JsonSerializer.Serialize(new { selection = items }, Json.Options);
    }

    [McpServerTool(Name = "select")]
    [Description("""
        Sets the selection on the user's canvas, to show them which objects you are talking about or to prepare what they will work on (e.g. "I selected the sun, pick a color for it").
        `targets` are ids or names (["o1","sole"]); an empty list clears the selection. It replaces the current selection and is not an edit: it does not change the document or the undo history.
        Returns the new selection like get_selection. Unknown ids or names fail with an explanatory error and leave the selection unchanged.
        """)]
    public string Select([Description("Ids or names of the objects to select; empty = select nothing.")] List<string>? targets = null, [Description(DocParam)] string? document = null)
    {
        var doc = Doc(document);
        var (bus, selection) = (doc.Bus, doc.Selection);
        var ids = Guard(() => bus.Read(d => (targets ?? []).Select(t => d.Find(t).Id).Distinct().ToList()));
        selection.Set(ids);
        return GetSelection(document);
    }

    [McpServerTool(Name = "get_changes", ReadOnly = true)]
    [Description("""
        Returns the changes applied after `sinceVersion`, including those made by the human with the mouse.
        Result: {"version":N,"changes":[{"version":V,"author":"human"|"llm:<name>","kind":"do"|"undo"|"redo","command":{...}}]}.
        Pass the `version` you last saw (from get_document or execute); use 0 for the full history.
        A "human" object.move/object.style/object.delete tells you what the user changed; "shape.create" includes the new object's id.
        Only the most recent changes are kept: if `sinceVersion` is older than that, the result has "truncated":true and lacks the oldest changes: call get_document to resync.
        """)]
    public string GetChanges([Description("Last version you know.")] long sinceVersion, [Description(DocParam)] string? document = null)
    {
        var bus = Doc(document).Bus;
        var (version, changes) = bus.GetChanges(sinceVersion);
        var floor = bus.LogFloor; // after: if the log got shorter in the meantime, better to report it than not
        return JsonSerializer.Serialize(new { version, truncated = sinceVersion < floor ? true : (bool?)null, changes }, Json.Options);
    }
}
