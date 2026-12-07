using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Quattromani.App;

/// <summary>Narrow windows: labels and secondary status items disappear, the side panel folds away and the top bar's tools that no longer fit move into a "⋯" menu.</summary>
public partial class MainWindow
{
    readonly StackPanel _overflowPanel = new() { Spacing = 8, Margin = new(4) };
    List<Control> _barItems = []; // the movable children of the top bar, in their original order
    int _barStart; // index in the top bar of the first movable item
    bool _overflowQueued, _panelAutoClosed;

    void InitResponsive()
    {
        OverflowButton.Flyout = new Flyout { Content = _overflowPanel, Placement = PlacementMode.BottomEdgeAlignedLeft };
        _barStart = TopStack.Children.IndexOf(GroupButton) - 1; // the separator before "Group"
        _barItems = TopStack.Children.Skip(_barStart).ToList();
        SizeChanged += (_, e) => { ApplyWidthTiers(e.NewSize.Width); UpdateTopBarOverflow(); };
        TopBar.SizeChanged += (_, _) => UpdateTopBarOverflow();
    }

    void ApplyWidthTiers(double w)
    {
        AgentLabel.IsVisible = w >= 1050;
        foreach (var b in new[] { GroupButton, UngroupButton, ClipButton, ArrangeButton, AlignButton })
            if (b.Content is StackPanel sp)
                foreach (var t in sp.Children.OfType<TextBlock>()) t.IsVisible = w >= 1150;
        CursorText.IsVisible = w >= 1000;
        PageViewCombo.IsVisible = w >= 900;
        ConnectedText.IsVisible = w >= 800;

        // The side panel folds away by itself when the window gets narrow, and comes back if it was us who closed it.
        if (w < 900 && SidePanel.IsVisible) { SetSidePanelOpen(false); _panelAutoClosed = true; }
        else if (w >= 900 && _panelAutoClosed) { SetSidePanelOpen(true); _panelAutoClosed = false; }
        else if (w >= 900) _panelAutoClosed = false;
    }

    // Moves the tools that do not fit, starting from the last one, into the flyout of the "⋯" button.
    void UpdateTopBarOverflow()
    {
        if (_overflowQueued) return;
        _overflowQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _overflowQueued = false;
            foreach (var c in _overflowPanel.Children.OfType<Control>().ToList())
            {
                _overflowPanel.Children.Remove(c);
                TopStack.Children.Insert(_barStart + _barItems.IndexOf(c), c);
            }
            foreach (var sep in _barItems.OfType<Border>()) sep.IsVisible = true;

            TopRight.Measure(Size.Infinity);
            var room = TopBar.Bounds.Width - TopBar.Padding.Left - TopBar.Padding.Right - TopRight.DesiredSize.Width - 8;
            var moved = false;
            while (true)
            {
                TopStack.Measure(Size.Infinity);
                if (TopStack.DesiredSize.Width <= room - (moved ? 46 : 0)) break;
                var last = _barItems.LastOrDefault(c => c.IsVisible && TopStack.Children.Contains(c));
                if (last == null) break;
                if (last is Border) { last.IsVisible = false; continue; } // a separator is dropped, not moved
                TopStack.Children.Remove(last);
                _overflowPanel.Children.Insert(0, last);
                moved = true;
            }
            OverflowButton.IsVisible = moved;
        }, DispatcherPriority.Loaded);
    }
}
