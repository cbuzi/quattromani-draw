using System.Numerics;
using System.Text.Json.Serialization;

namespace Quattromani.Core;

/// <summary>
/// Quattro-Clip: puts objects inside a shape (rectangle, ellipse or path): they are only visible within it.
/// The container becomes a clip that takes its id and name. If the container is already a clip, the contents are added to it.
/// </summary>
public sealed class CreateClip : Command
{
    /// <summary>Id or name of the shape (or of an existing clip) that clips.</summary>
    public string Container { get; set; } = "";
    /// <summary>Ids or names of the objects to put inside; they must be at the same level as the container.</summary>
    public List<string> Contents { get; set; } = [];
    /// <summary>Optional name of the clip (default: the name of the container).</summary>
    public string? Name { get; set; }

    ClipObject? _clip;
    bool _appended;
    List<SceneObject> _list = [];
    List<SceneObject> _before = [];
    List<(SceneObject Obj, Matrix3x2 Transform)> _oldTransforms = [];
    (SceneObject Shape, string Id, string? Name)? _oldShape;

    [JsonIgnore] public override IEnumerable<string> CreatedIds => _clip is null ? [] : [_clip.Id];
    [JsonIgnore] public override IEnumerable<string> AffectedIds => _clip is null ? [] : _clip.Children.Select(c => c.Id).Prepend(_clip.Id);

    public override void Apply(Document doc)
    {
        if (Container == "") throw new CommandException("clip.create: 'container' is missing. Give the id or name of the shape that clips, e.g. {\"cmd\":\"clip.create\",\"container\":\"frame\",\"contents\":[\"photo\"]}.");
        if (Contents.Count == 0) throw new CommandException("clip.create: 'contents' is empty. Pass the ids or names of the objects to put inside the container, e.g. [\"photo\",\"logo\"].");
        var target = doc.FindEditable(Container);
        var contents = Contents.Select(t => doc.FindEditable(t)).Distinct().ToList();
        if (contents.Contains(target)) throw new CommandException("clip.create: the container cannot also be one of the contents.");
        if (target is not (RectangleObject or EllipseObject or PathObject or ClipObject))
            throw new CommandException($"clip.create: '{target.Name ?? target.Id}' is a {target.Type}: the container must be a rectangle, ellipse, path or an existing clip (convert text with shape.toPath; for groups use shape.boolean or ungroup them first).");
        _list = doc.ContainerOf(target)!;
        if (contents.Any(o => doc.ContainerOf(o) != _list))
            throw new CommandException("clip.create: the container and the contents must be at the same level (same layer or same group).");

        _before = [.. _list];
        _oldTransforms = contents.Select(o => (o, o.Transform)).ToList();
        _appended = target is ClipObject;
        foreach (var o in contents) _list.Remove(o);

        if (target is ClipObject existing)
        {
            _clip = existing;
            if (!Matrix3x2.Invert(existing.ChildSpace, out var inv)) throw new CommandException("clip.create: the clip is collapsed (zero size) and cannot take contents.");
            foreach (var c in contents) c.Transform *= inv; // same position on the page, in the clip's space
            existing.Children.AddRange(contents);
            return;
        }

        _oldShape = (target, target.Id, target.Name);
        if (_clip == null)
        {
            var b = target.Bounds;
            _clip = new ClipObject { Shape = target, X = b.X, Y = b.Y, Width = b.Width, Height = b.Height, Source = b, Hidden = target.Hidden, Locked = target.Locked };
        }
        _clip.Id = target.Id;
        _clip.Name = Name ?? target.Name;
        _clip.Children.Clear();
        _clip.Children.AddRange(contents);
        (target.Id, target.Name) = ("", null);
        // The clip takes the place (z-order) of the container.
        _list[_list.IndexOf(target)] = _clip;
    }

    public override void Undo(Document doc)
    {
        _list.Clear();
        _list.AddRange(_before);
        foreach (var (o, t) in _oldTransforms) o.Transform = t;
        if (_appended) _clip!.Children.RemoveAll(c => _oldTransforms.Any(e => e.Obj == c));
        else if (_oldShape is var (shape, id, name)) (shape.Id, shape.Name) = (id, name);
    }
}

/// <summary>Dissolves a Quattro-Clip: the container becomes a normal shape again and the contents are free (not clipped any more), all in place.</summary>
public sealed class ReleaseClip : Command
{
    public List<string> Targets { get; set; } = [];

    List<(ClipObject Clip, List<SceneObject> List, List<SceneObject> Before, List<(SceneObject Obj, Matrix3x2 Transform)> Old, (bool Hidden, bool Locked, double Opacity) Shape)> _done = [];

    [JsonIgnore] public override IEnumerable<string> AffectedIds => _done.SelectMany(d => d.Clip.Children.Select(c => c.Id).Prepend(d.Clip.Id));

    public override void Apply(Document doc)
    {
        if (Targets.Count == 0) throw new CommandException("clip.release: 'targets' is empty. Pass the id or name of a Quattro-Clip.");
        var objs = Targets.Select(t => doc.FindEditable(t)).Distinct().ToList();
        if (objs.FirstOrDefault(o => o is not ClipObject) is { } other)
            throw new CommandException($"clip.release: '{other.Name ?? other.Id}' is a {other.Type}, not a Quattro-Clip.");

        _done = [];
        foreach (var clip in objs.Cast<ClipObject>())
        {
            var list = doc.ContainerOf(clip)!;
            var shape = clip.Shape;
            var space = clip.Fit * clip.Transform;
            var old = clip.Children.Select(c => (c, c.Transform)).Prepend((shape, shape.Transform)).ToList();
            _done.Add((clip, list, [.. list], old, (shape.Hidden, shape.Locked, shape.Opacity)));

            shape.Transform *= space;
            if (clip.LockContents) foreach (var c in clip.Children) c.Transform *= space;
            (shape.Id, shape.Name, shape.Hidden, shape.Locked, shape.Opacity) = (clip.Id, clip.Name, clip.Hidden, clip.Locked, shape.Opacity * clip.Opacity);
            var index = list.IndexOf(clip);
            list.RemoveAt(index);
            list.Insert(index, shape);
            list.InsertRange(index + 1, clip.Children);
        }
    }

    public override void Undo(Document doc)
    {
        for (var i = _done.Count - 1; i >= 0; i--)
        {
            var (clip, list, before, old, s) = _done[i];
            list.Clear();
            list.AddRange(before);
            foreach (var (o, t) in old) o.Transform = t;
            (clip.Shape.Id, clip.Shape.Name, clip.Shape.Hidden, clip.Shape.Locked, clip.Shape.Opacity) = ("", null, s.Hidden, s.Locked, s.Opacity);
        }
    }
}

/// <summary>Changes the options of a Quattro-Clip: with lockContents the contents follow the container when it is moved, resized or rotated.</summary>
public sealed class SetClip : Command
{
    public string Target { get; set; } = "";
    public bool? LockContents { get; set; }

    ClipObject? _clip;
    bool _oldLock;
    List<(SceneObject Obj, Matrix3x2 Transform)> _old = [];

    [JsonIgnore] public override IEnumerable<string> AffectedIds => _clip is null ? [] : [_clip.Id];

    public override void Apply(Document doc)
    {
        if (Target == "") throw new CommandException("clip.set: 'target' is missing. Example: {\"cmd\":\"clip.set\",\"target\":\"card\",\"lockContents\":false}.");
        if (LockContents is null) throw new CommandException("clip.set: nothing to change. Give 'lockContents' (true: contents follow the container; false: they stay put when it moves).");
        if (doc.FindEditable(Target) is not ClipObject clip) throw new CommandException($"clip.set: '{Target}' is not a Quattro-Clip.");
        _clip = clip;
        _oldLock = clip.LockContents;
        _old = clip.Children.Select(c => (c, c.Transform)).ToList();
        if (clip.LockContents == LockContents) return;

        // The contents keep their place on the page: they change space.
        var space = clip.Fit * clip.Transform;
        if (LockContents == true)
        {
            if (!Matrix3x2.Invert(space, out var inv)) throw new CommandException("clip.set: the clip is collapsed (zero size): resize it first.");
            foreach (var c in clip.Children) c.Transform *= inv;
        }
        else foreach (var c in clip.Children) c.Transform *= space;
        clip.LockContents = LockContents.Value;
    }

    public override void Undo(Document doc)
    {
        _clip!.LockContents = _oldLock;
        foreach (var (o, t) in _old) o.Transform = t;
    }
}
