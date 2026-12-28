using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>The top of a panel at the bottom of the window that has no tabs (Agents, Database): its name, what it offers, and – to hide it.</summary>
internal static class PanelHead
{
    public const double Height = 44;

    public static TextBlock Title(string text) => new()
    {
        Text = text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.Text1), VerticalAlignment = VerticalAlignment.Center,
    };

    /// <param name="hide">Null: no –.</param>
    /// <param name="items">From the left; what comes after a null is at the right.</param>
    public static Border Bar(Action? hide, params FrameworkElement?[] items)
    {
        static StackPanel Side() => new() { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        var (left, right) = (Side(), Side());
        right.Spacing = 8;
        var to = left;
        foreach (var item in items)
            if (item is null) to = right;
            else to.Children.Add(item);
        if (hide is not null)
        {
            var button = TitleBarPanelButton.HeaderButton(new FontIcon { Glyph = "\uE738", FontSize = 12 }, "Hide panel");
            button.Click += (_, _) => hide();
            right.Children.Add(button);
        }
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(right, 1);
        row.Children.Add(left);
        row.Children.Add(right);
        return new Border { Height = Height, Padding = new Thickness(16, 0, 8, 0), BorderBrush = Theme.B(Theme.Current.Border), BorderThickness = new Thickness(0, 0, 0, 1), Child = row };
    }
}
