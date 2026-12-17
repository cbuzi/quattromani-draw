using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Quattromani.Core;

namespace Quattromani.App;

/// <summary>Open documents: one tab each. The canvas, the panels and the bars always show the one in front.</summary>
public partial class MainWindow
{
    readonly Workspace _ws = App.Workspace;
    DocSession _doc = App.Workspace.Active; // the document the window shows

    CommandBus _bus => _doc.Bus;

    sealed class Tab(DocSession session)
    {
        public DocSession Session { get; } = session;
        public Border Root { get; } = new() { CornerRadius = new(8, 8, 0, 0), Padding = new(12, 0, 4, 0), MinWidth = 90, MaxWidth = 220, Cursor = new Cursor(StandardCursorType.Hand) };
        public TextBlock Title { get; } = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12.5 };
        public Ellipse Dot { get; } = new() { Width = 7, Height = 7, Margin = new(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        public Button Close { get; } = new() { Content = "×", Classes = { "bar" }, Width = 20, Height = 20, Padding = new(0, 0, 0, 2), Margin = new(4, 0, 0, 0), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new(5) };
    }

    readonly List<Tab> _tabs = [];

    void InitTabs()
    {
        _ws.GetSelection = s => s == _doc ? Canvas.SelectedIds.ToList() : s.View?.Selection ?? [];
        _ws.SetSelection = (s, ids) =>
        {
            if (s == _doc) Canvas.SetSelection(ids);
            else s.View = s.View is { } v ? v with { Selection = [.. ids], IsolatedId = null } : null; // without a saved view the page is fitted and nothing is selected
        };

        foreach (var s in _ws.Sessions) Hook(s);
        _ws.SessionAdded += Hook; // from any thread: the subscription cannot wait for the UI thread or the first changes would be lost
        _ws.ActiveChanged += () => Dispatcher.UIThread.Post(() => AttachDocument(_ws.Active));
        _ws.TabsChanged += () => Dispatcher.UIThread.Post(() => { UpdateTitle(); RefreshRecent(); RefreshTabs(); });
        ActualThemeVariantChanged += (_, _) => RefreshTabs();
        NewTabButton.Click += async (_, _) => await NewDocumentAsync();
        RefreshTabs();
    }

    void Hook(DocSession s)
    {
        s.SeenVersion = s.Bus.Version;
        s.Bus.Changed += () => Dispatcher.UIThread.Post(() => OnBusChanged(s));
    }

    /// <summary>Shows a document in the canvas, panels and bars (UI thread). Its view (zoom, scroll, selection) comes back as it was.</summary>
    void AttachDocument(DocSession s)
    {
        if (s == _doc || !_ws.Contains(s)) { RefreshTabs(); return; }
        CommitTextEdit();
        CommitRename();
        if (_ws.Contains(_doc)) _doc.View = Canvas.SaveView();
        _doc = s;
        s.AgentActive = false;
        _liveInfo = null;
        Canvas.Attach(s.Bus, s.View);
        s.View = null;
        Refresh();
        RefreshTabs();
        Canvas.Focus();
    }

    /// <summary>Brings a tab to the front now (the user is about to be asked something about it).</summary>
    void ShowTab(DocSession s)
    {
        _ws.Activate(s);
        AttachDocument(s);
    }

    void RefreshTabs()
    {
        var sessions = _ws.Sessions;
        if (!sessions.SequenceEqual(_tabs.Select(t => t.Session)))
        {
            _tabs.RemoveAll(t => !sessions.Contains(t.Session));
            foreach (var s in sessions.Where(s => _tabs.All(t => t.Session != s))) _tabs.Add(BuildTab(s));
            _tabs.Sort((a, b) => sessions.ToList().IndexOf(a.Session).CompareTo(sessions.ToList().IndexOf(b.Session)));
            TabStrip.Children.Clear();
            foreach (var t in _tabs) TabStrip.Children.Add(t.Root);
        }

        var dark = ActualThemeVariant == ThemeVariant.Dark;
        IBrush Res(string key) => this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Transparent;
        foreach (var t in _tabs)
        {
            var active = t.Session == _doc;
            var dirty = t.Session.Files.IsDirty;
            t.Title.Text = t.Session.Name;
            t.Title.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
            t.Title.Opacity = active ? 1 : 0.65;
            t.Root.Background = active ? Res("PanelBg") : Brushes.Transparent;
            // A dot after the name: the agent is drawing here (accent) or there are unsaved changes (gray).
            t.Dot.IsVisible = t.Session.AgentActive || dirty;
            t.Dot.Fill = t.Session.AgentActive ? new SolidColorBrush(Color.Parse("#A855F7")) : new SolidColorBrush(dark ? Color.Parse("#9CA3AF") : Color.Parse("#6B7280"));
            ToolTip.SetTip(t.Root, t.Session.Files.CurrentPath ?? t.Session.Name);
            t.Close.Opacity = active ? 0.7 : 0;
        }
    }

    Tab BuildTab(DocSession s)
    {
        var t = new Tab(s);
        t.Root.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { t.Title, t.Dot, t.Close } };
        t.Root.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(t.Root);
            if (e.Source is Visual v && v.GetSelfAndVisualAncestors().Contains(t.Close)) return;
            if (point.Properties.IsMiddleButtonPressed) _ = CloseTabAsync(s);
            else if (point.Properties.IsLeftButtonPressed) ShowTab(s);
        };
        t.Root.PointerEntered += (_, _) => t.Close.Opacity = 0.7;
        t.Root.PointerExited += (_, _) => t.Close.Opacity = t.Session == _doc ? 0.7 : 0;
        t.Close.Click += async (_, _) => await CloseTabAsync(s);
        return t;
    }

    /// <summary>Closes a tab; with unsaved changes it asks first (false = the user cancelled).</summary>
    async Task<bool> CloseTabAsync(DocSession s)
    {
        if (!_ws.Contains(s)) return true;
        ShowTab(s);
        if (!await ConfirmDiscardAsync()) return false;
        _ws.Remove(s);
        AttachDocument(_ws.Active);
        return true;
    }

    Task<bool> CloseCurrentTabAsync() => CloseTabAsync(_doc);

    /// <summary>Next (or previous) tab, wrapping around.</summary>
    void CycleTab(int step)
    {
        var all = _ws.Sessions;
        if (all.Count > 1) ShowTab(all[(all.ToList().IndexOf(_doc) + step + all.Count) % all.Count]);
    }
}
