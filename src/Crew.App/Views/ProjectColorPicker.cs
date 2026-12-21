using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Picking a project's colour (how its name shows on issues, the board and the Git tab): the theme's project colours
/// as swatches, the one picked ringed, and Auto (the colour its name gets by itself). Settings → Projects and the Git
/// tab's Project settings both open this one.
/// </summary>
internal static class ProjectColorPicker
{
    /// <summary>
    /// Opens the swatches at <paramref name="anchor"/>; <paramref name="picked"/> gets the colour picked, or null for
    /// Auto. <paramref name="current"/>: the colour chosen now (null: Auto).
    /// </summary>
    public static void Show(FrameworkElement anchor, string name, string? current, Action<string?> picked)
    {
        var p = Theme.Current;
        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 34, ItemHeight = 34, MaximumRowsOrColumns = 6 };
        var choices = Theme.ProjectChoices.Concat([p.Accent, p.Critical, p.Success, p.Warning])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var hex in choices)
        {
            var swatch = new Button
            {
                Width = 28, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                Background = Theme.B(hex),
                BorderThickness = new Thickness(2),
                BorderBrush = string.Equals(hex, current, StringComparison.OrdinalIgnoreCase) ? Theme.B(p.Text1) : Theme.B(p.Page, 0),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(swatch, hex);
            swatch.Click += (_, _) => { flyout.Hide(); picked(hex); };
            grid.Children.Add(swatch);
        }
        var auto = CrewButton("\uE72C", "Auto", text: true);
        auto.Click += (_, _) => { flyout.Hide(); picked(null); };
        var title = new TextBlock { Text = name, FontSize = 12, Foreground = Theme.B(p.Text2) };
        flyout.Content = new StackPanel { Spacing = 8, Children = { title, grid, auto } };
        flyout.ShowAt(anchor);
    }
}
