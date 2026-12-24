using Crew.App.Services;
using Crew.Core.Jira;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;

namespace Crew.App.Views;

/// <summary>Files dragged over a place that takes them, the same everywhere (an agent's box, a chat): a dashed outline and what a drop does.</summary>
internal static class DropArea
{
    /// <summary>
    /// Files dropped anywhere on <paramref name="area"/> go to <paramref name="add"/>; <paramref name="zone"/>
    /// (<see cref="Zone"/>, placed by the caller) shows while they're dragged over it.
    /// </summary>
    public static void Accept(UIElement area, Border zone, Action<IReadOnlyList<UploadFile>> add, Action<string> error, long most = 0)
    {
        ActionControls.AcceptImageDrops(area, files => { zone.Visibility = Visibility.Collapsed; add(files); }, error, anyFile: true, most);
        area.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems)) zone.Visibility = Visibility.Visible;
        }), handledEventsToo: true);
        // A leave bubbles up from each child crossed: only one past the area's edge ends the drag here.
        area.AddHandler(UIElement.DragLeaveEvent, new DragEventHandler((_, e) =>
        {
            if (area is not FrameworkElement f) return;
            var at = e.GetPosition(f);
            if (at.X <= 0 || at.Y <= 0 || at.X >= f.ActualWidth || at.Y >= f.ActualHeight) zone.Visibility = Visibility.Collapsed;
        }), handledEventsToo: true);
        area.AddHandler(UIElement.DropEvent, new DragEventHandler((_, _) => zone.Visibility = Visibility.Collapsed), handledEventsToo: true);
    }

    /// <summary>The outline and its words, hidden until files are dragged over.</summary>
    public static Border Zone(string title)
    {
        var p = Theme.Current;
        var outline = new Rectangle
        {
            Stroke = Theme.B(p.AccentText),
            StrokeThickness = 1.5,
            StrokeDashArray = [5, 4],
            RadiusX = 10,
            RadiusY = 10,
        };
        var words = new StackPanel
        {
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = "\uEB9F", FontSize = 20, Foreground = Theme.B(p.AccentText) },
                new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "Images and files", FontSize = 12, Foreground = Theme.B(p.Text2), HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
        return new Border
        {
            Background = Theme.B(p.Card2),
            CornerRadius = new CornerRadius(10),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = new Grid { Children = { outline, words } },
        };
    }
}
