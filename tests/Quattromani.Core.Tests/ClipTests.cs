using Quattromani.Core;

namespace Quattromani.Core.Tests;

public class ClipTests
{
    // A frame (100x100 at 0,0) with a photo bigger than it (-50,-50, 200x200) inside.
    static CommandBus Clipped()
    {
        var bus = T.NewBus();
        bus.Rect("photo", -50, -50, 200, 200, "#00FF00");
        bus.Rect("frame", 0, 0, 100, 100);
        bus.Execute([new CreateClip { Container = "frame", Contents = ["photo"] }]);
        return bus;
    }

    [Fact]
    public void Create_takes_the_id_name_and_place_of_the_container()
    {
        var bus = T.NewBus();
        bus.Rect("a");
        var photo = bus.Rect("photo", -50, -50, 200, 200);
        var frameId = bus.Rect("frame", 0, 0, 100, 100);
        bus.Rect("top", 300, 300);

        var res = bus.Execute([new CreateClip { Container = "frame", Contents = ["photo"] }]);

        Assert.Equal([frameId], res.CreatedIds);
        var layer = bus.Document.Pages[0].Layers[0].Objects;
        Assert.Equal(["a", "frame", "top"], layer.Select(o => o.Name)); // the clip is where the container was
        var clip = Assert.IsType<ClipObject>(layer[1]);
        Assert.Equal(frameId, clip.Id);
        Assert.Equal([photo], clip.Children.Select(c => c.Id));
        T.AssertBox(new(0, 0, 100, 100), bus.Bounds("frame")); // bounds = those of the container
        T.AssertBox(new(-50, -50, 200, 200), bus.Bounds("photo")); // the contents stay where they are
        Assert.Same(clip, bus.Document.Find("frame"));
    }

    [Fact]
    public void Undo_and_redo_restore_the_container_and_the_contents()
    {
        var bus = Clipped();
        bus.Undo();
        var layer = bus.Document.Pages[0].Layers[0].Objects;
        Assert.Equal(["photo", "frame"], layer.Select(o => o.Name));
        Assert.All(layer, o => Assert.IsType<RectangleObject>(o));
        bus.Redo();
        Assert.IsType<ClipObject>(Assert.Single(bus.Document.Pages[0].Layers[0].Objects));
        Assert.Equal("photo", bus.Document.Find("photo").Name);
    }

    [Fact]
    public void Adding_to_an_existing_clip_appends_the_contents()
    {
        var bus = Clipped();
        bus.Rect("logo", 300, 300, 10, 10);
        bus.Execute([new CreateClip { Container = "frame", Contents = ["logo"] }]);
        var clip = (ClipObject)bus.Document.Find("frame");
        Assert.Equal(["photo", "logo"], clip.Children.Select(c => c.Name));
        T.AssertBox(new(300, 300, 10, 10), bus.Bounds("logo"));
        bus.Undo();
        Assert.Equal(["photo"], clip.Children.Select(c => c.Name));
        Assert.Equal("logo", bus.Document.Pages[0].Layers[0].Objects.Last().Name);
    }

    [Fact]
    public void Create_rejects_bad_containers_and_levels()
    {
        var bus = T.NewBus();
        bus.Rect("a"); bus.Rect("b");
        bus.Execute([new GroupObjects { Targets = ["a", "b"], Name = "g" }]);
        bus.Rect("c"); bus.Rect("d");
        var ex = Assert.Throws<CommandException>(() => bus.Execute([new CreateClip { Container = "g", Contents = ["c"] }]));
        Assert.Contains("rectangle, ellipse, path", ex.Message);
        Assert.Throws<CommandException>(() => bus.Execute([new CreateClip { Container = "c", Contents = ["a"] }])); // different level
        Assert.Throws<CommandException>(() => bus.Execute([new CreateClip { Container = "c", Contents = ["c"] }]));
        Assert.Throws<CommandException>(() => bus.Execute([new CreateClip { Container = "c", Contents = [] }]));
    }

    [Fact]
    public void Moving_a_locked_clip_moves_the_contents_too_and_unlocked_only_the_container()
    {
        var bus = Clipped();
        bus.Execute([new MoveObjects { Targets = ["frame"], Dx = 10, Dy = 20 }]);
        T.AssertBox(new(10, 20, 100, 100), bus.Bounds("frame"));
        T.AssertBox(new(-40, -30, 200, 200), bus.Bounds("photo"));

        bus.Execute([new SetClip { Target = "frame", LockContents = false }]);
        T.AssertBox(new(-40, -30, 200, 200), bus.Bounds("photo")); // toggling does not move anything
        bus.Execute([new MoveObjects { Targets = ["frame"], Dx = 5, Dy = 5 }]);
        T.AssertBox(new(15, 25, 100, 100), bus.Bounds("frame"));
        T.AssertBox(new(-40, -30, 200, 200), bus.Bounds("photo"));

        bus.Execute([new SetClip { Target = "frame", LockContents = true }]);
        T.AssertBox(new(-40, -30, 200, 200), bus.Bounds("photo"));
        bus.Execute([new MoveObjects { Targets = ["frame"], Dx = 1, Dy = 1 }]);
        T.AssertBox(new(-39, -29, 200, 200), bus.Bounds("photo"));
    }

    [Fact]
    public void Resizing_a_locked_clip_scales_the_contents()
    {
        var bus = Clipped();
        bus.Execute([new ResizeObject { Targets = ["frame"], Width = 200, Height = 200 }]);
        T.AssertBox(new(0, 0, 200, 200), bus.Bounds("frame"));
        T.AssertBox(new(-100, -100, 400, 400), bus.Bounds("photo"));
    }

    [Fact]
    public void Contents_can_be_moved_inside_a_rotated_clip()
    {
        var bus = Clipped();
        bus.Execute([new RotateObjects { Targets = ["frame"], Degrees = 90 }]);
        var before = bus.Bounds("photo");
        bus.Execute([new MoveObjects { Targets = ["photo"], Dx = 10, Dy = 0 }]); // like in a group: in the clip's space, rotated by 90° here
        T.AssertBox(new(before.X, before.Y + 10, before.Width, before.Height), bus.Bounds("photo"));
    }

    [Fact]
    public void Release_gives_back_the_shape_and_the_free_contents_in_place()
    {
        var bus = Clipped();
        bus.Execute([new MoveObjects { Targets = ["frame"], Dx = 10, Dy = 10 }, new ResizeObject { Targets = ["frame"], Width = 50 }]);
        var frame = bus.Bounds("frame"); var photo = bus.Bounds("photo");

        bus.Execute([new ReleaseClip { Targets = ["frame"] }]);

        Assert.Equal(["frame", "photo"], bus.Document.Pages[0].Layers[0].Objects.Select(o => o.Name)); // container below its contents
        Assert.All(bus.Document.Pages[0].Layers[0].Objects, o => Assert.IsType<RectangleObject>(o));
        T.AssertBox(frame, bus.Bounds("frame"));
        T.AssertBox(photo, bus.Bounds("photo"));

        bus.Undo();
        Assert.IsType<ClipObject>(bus.Document.Find("frame"));
        T.AssertBox(frame, bus.Bounds("frame"));
        T.AssertBox(photo, bus.Bounds("photo"));
    }

    [Fact]
    public void Style_of_a_clip_goes_to_the_container_and_opacity_to_the_clip()
    {
        var bus = Clipped();
        bus.Execute([new SetStyle { Targets = ["frame"], Fill = "#0000FF", Opacity = 0.5 }]);
        var clip = (ClipObject)bus.Document.Find("frame");
        Assert.Equal("#0000FF", clip.Shape.Fill);
        Assert.Equal("#00FF00", clip.Children[0].Fill); // the contents are not touched
        Assert.Equal(0.5, clip.Opacity);
        bus.Undo();
        Assert.Equal("#FF0000", clip.Shape.Fill);
    }

    [Fact]
    public void Save_load_and_duplicate_keep_the_clip()
    {
        var bus = Clipped();
        bus.Execute([new SetClip { Target = "frame", LockContents = false }]);
        var loaded = DocumentFile.Load(DocumentFile.Save(bus.Document));
        var clip = Assert.IsType<ClipObject>(loaded.Find("frame"));
        Assert.False(clip.LockContents);
        Assert.Equal("photo", Assert.Single(clip.Children).Name);
        Assert.Equal(bus.Bounds("frame"), loaded.PageBounds(clip));

        var res = bus.Execute([new DuplicateObjects { Targets = ["frame"] }]);
        var copy = Assert.IsType<ClipObject>(bus.Document.Find(res.CreatedIds[0]));
        Assert.NotEqual("", copy.Id);
        Assert.NotEqual("photo", Assert.Single(copy.Children).Name); // names stay unique
        Assert.Equal(2, bus.Document.AllObjects.OfType<ClipObject>().Count());
    }

    [Fact]
    public void Errors_for_commands_that_do_not_apply_to_clips()
    {
        var bus = Clipped();
        Assert.Contains("clip.release", Assert.Throws<CommandException>(() => bus.Execute([new UngroupObjects { Targets = ["frame"] }])).Message);
        Assert.Contains("clip.release", Assert.Throws<CommandException>(() => bus.Execute([new ConvertToPath { Targets = ["frame"] }])).Message);
        Assert.Throws<CommandException>(() => bus.Execute([new ReleaseClip { Targets = ["photo"] }]));
    }
}
