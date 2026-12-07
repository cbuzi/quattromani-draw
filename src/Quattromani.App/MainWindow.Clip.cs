using Quattromani.Core;

namespace Quattromani.App;

/// <summary>Quattro-Clip: put the selected objects inside a shape, release them, lock or unlock the contents.</summary>
public partial class MainWindow
{
    /// <summary>What the selection allows: place (2+ objects, one of them a shape), release (only clips), and the lock state of the selected clip.</summary>
    (bool CanPlace, bool CanRelease, bool? Locked) ClipState() => _bus.Read(d =>
    {
        var objs = Canvas.SelectedIds.Select(id => d.AllObjects.FirstOrDefault(o => o.Id == id)).OfType<SceneObject>().ToList();
        var release = objs.Count > 0 && objs.All(o => o is ClipObject);
        var place = objs.Count >= 2 && objs.Any(IsContainer);
        return (place, release, objs is [ClipObject c] ? c.LockContents : (bool?)null);
    });

    static bool IsContainer(SceneObject o) => o is RectangleObject or EllipseObject or PathObject or ClipObject;

    /// <summary>The topmost selected shape becomes the container; the other selected objects go inside it. Only clips selected: they are released.</summary>
    void PlaceInside()
    {
        var plan = _bus.Read<(string Id, List<string> Contents)?>(d =>
        {
            var objs = Canvas.SelectedIds.Select(id => d.AllObjects.FirstOrDefault(o => o.Id == id)).OfType<SceneObject>().ToList();
            var container = objs.Where(IsContainer).OrderBy(o => d.ContainerOf(o)?.IndexOf(o) ?? 0).LastOrDefault();
            return container is null ? null : (container.Id, Contents: objs.Where(o => o != container).Select(o => o.Id).ToList());
        });
        if (plan is not { } p || p.Contents.Count == 0) return;
        if (Exec(new CreateClip { Container = p.Id, Contents = p.Contents }) != null) Canvas.Select(p.Id);
    }

    void ReleaseClips()
    {
        // The contents' ids must be read first: after the command the clip no longer exists.
        var clips = _bus.Read(d => Canvas.SelectedIds
            .Select(id => d.AllObjects.FirstOrDefault(o => o.Id == id)).OfType<ClipObject>()
            .Select(c => (c.Id, Items: c.Children.Select(ch => ch.Id).Prepend(c.Id).ToList())).ToList());
        if (clips.Count == 0) return;
        if (Exec(new ReleaseClip { Targets = clips.Select(c => c.Id).ToList() }) != null)
            Canvas.SetSelection(clips.SelectMany(c => c.Items));
    }

    /// <summary>The button and the shortcut: release if only clips are selected, otherwise place inside.</summary>
    void ClipSelected()
    {
        if (ClipState().CanRelease) ReleaseClips(); else PlaceInside();
    }

    void ToggleClipLock()
    {
        if (ClipState().Locked is { } locked && Canvas.SelectedId is { } id) Exec(new SetClip { Target = id, LockContents = !locked });
    }
}
