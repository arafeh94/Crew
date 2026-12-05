using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// What a picker's Auto answers: the choice Jeff picked (its tag) with a short note ("Good fit"), or a problem to show
/// instead; <paramref name="Buttons"/> go on its toast (More: what Jeff was given; Settings: set Jeff up), and
/// <paramref name="Scores"/> (tag → 0 to 1) shows on every scored row.
/// </summary>
public sealed record AutoAnswer(string? Tag, string? Note, string? Problem, IReadOnlyList<CrewToast.Button> Buttons,
    IReadOnlyDictionary<string, double>? Scores = null);

/// <summary>
/// The Auto look shared by every picker that has one (people, parent): the "⚡ Auto" row, a scored row's muted score
/// at the right edge, and the pick's "⚡ Strong fit · 90%" in the accent.
/// </summary>
internal static class AutoUi
{
    /// <summary>The Auto row's tag (never a choice: it asks Jeff).</summary>
    public const string Tag = "auto:";

    public static string Percent(double v) => v < 0.005 ? "<1%" : $"{Math.Round(v * 100):0}%";

    /// <summary>
    /// The Auto row: a lightning in the accent, then <paramref name="text"/> ("Auto", "Picking…"); once Jeff has
    /// answered, a small accent "More" at the right edge (what Jeff was given and how it scored each choice), so no
    /// toast covers the open list.
    /// </summary>
    public static FrameworkElement Row(TextBlock text, Action? more = null)
    {
        var p = Crew.App.Services.Theme.Current;
        text.VerticalAlignment = VerticalAlignment.Center;
        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new FontIcon { Glyph = "\uE945", FontSize = 13, Foreground = Crew.App.Services.Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center },
                text,
            },
        };
        if (more is null) return left;
        var button = new Button
        {
            Content = "More",
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Padding = new Thickness(8, 1, 8, 2),
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        WindowHelpers.Paint(button, WindowHelpers.Hex(p.Page, 0), WindowHelpers.Hex(p.Accent, 0x26), WindowHelpers.Hex(p.Accent, 0x40),
            WindowHelpers.Hex(p.AccentText), WindowHelpers.Hex(p.AccentText), WindowHelpers.Hex(p.Page, 0), WindowHelpers.Hex(p.Page, 0));
        button.CornerRadius = new CornerRadius(4);
        button.Tapped += (_, e) => e.Handled = true; // not the row's own tap (that would ask again)
        button.Click += (_, _) => more();
        return Line(left, button);
    }

    /// <summary>A row: <paramref name="left"/> taking the room, <paramref name="right"/> at the right edge.</summary>
    private static Grid Line(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>A scored row's right edge: its score, muted, right-aligned in one column.</summary>
    public static FrameworkElement Score(double score) => new TextBlock
    {
        Text = Percent(score),
        FontSize = 12,
        MinWidth = 32,
        TextAlignment = TextAlignment.Right,
        Foreground = Crew.App.Services.Theme.B(Crew.App.Services.Theme.Current.Text3),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>The pick's right edge: the lightning, the note and its score, in the accent.</summary>
    public static FrameworkElement Picked(string? note, double? score)
    {
        var p = Crew.App.Services.Theme.Current;
        var label = note ?? "";
        if (score is { } s) label += (label.Length > 0 ? " · " : "") + Percent(s);
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = "\uE945", FontSize = 12, Foreground = Crew.App.Services.Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = label, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Crew.App.Services.Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center },
            },
        };
    }

    /// <summary>A row: the label on the left (trimmed when long), <paramref name="right"/> at the right edge.</summary>
    public static Grid Line(string label, FrameworkElement? right, bool bold)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock
        {
            Text = label,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (right is not null)
        {
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
        }
        return grid;
    }
}
