using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Quattromani.App;

/// <summary>Asks how strongly the bitmaps are compressed in the exported PDF.</summary>
sealed class PdfQualityWindow : Window
{
    public static readonly (string Name, int Quality)[] Levels =
    [
        ("Maximum – lossless, larger file", 101),
        ("High – JPEG 90, smaller file", 90),
        ("Compact – JPEG 70, smallest file", 70),
    ];

    int? _quality; // null = cancelled

    PdfQualityWindow()
    {
        Title = "Export PDF";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var combo = new ComboBox { ItemsSource = Levels.Select(l => l.Name).ToList(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var export = new Button { Content = "Export", IsDefault = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        export.Click += (_, _) => { _quality = Levels[Math.Max(combo.SelectedIndex, 0)].Quality; Close(); };
        cancel.Click += (_, _) => Close();

        Content = new StackPanel
        {
            Margin = new Thickness(24), Spacing = 14,
            Children =
            {
                new TextBlock { Text = "Bitmap quality", FontWeight = FontWeight.SemiBold, FontSize = 15 },
                new TextBlock { Text = "Text and shapes always stay vector; this only affects the images.", Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
                combo,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 6, 0, 0),
                    Children = { cancel, export },
                },
            },
        };
    }

    public static async Task<int?> ShowAsync(Window owner)
    {
        var w = new PdfQualityWindow();
        await w.ShowDialog(owner);
        return w._quality;
    }
}
