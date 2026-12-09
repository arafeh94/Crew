using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// One row of a feed, shared by Home's Activity feed and an issue's History: avatar, name, the change (status pills
/// from → to, a neutral pill, a verb), and the time on the right. A clickable row lights a rounded tile set in from the
/// dividers. The change's pills shorten their text to fit the column (with …) instead of being cut off.
/// </summary>
internal static class FeedRow
{
    public const double Height = 44;
    private const double AvatarColumn = 32, TimeColumn = 56, Inset = 8;

    /// <summary>A built row: its root (with the divider), the grid whose cells change in place, and the time.</summary>
    public sealed record Parts(Border Root, Grid Grid, TextBlock Time);

    /// <summary>
    /// Builds a row. <paramref name="person"/> null: a notice, <paramref name="text"/> across the row. With
    /// <paramref name="open"/>, the row is clickable; buttons inside <paramref name="change"/> stay their own targets.
    /// </summary>
    public static Parts Build(string? person, string text, StackPanel? change, string time, double nameWidth, Action? open = null, string? automationName = null)
    {
        var p = Theme.Current;
        var grid = new Grid { Height = Height - 6 }; // inside the hover tile, 3 px from the dividers
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(AvatarColumn) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(nameWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TimeColumn) }); // the time, 8 px in from the edge
        var timeText = new TextBlock { Text = time, FontSize = 12, Foreground = Theme.B(p.Text3), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        Grid.SetColumn(timeText, 3);

        if (person is null)
        {
            var notice = new TextBlock { Text = text, FontSize = 13, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumnSpan(notice, 3);
            grid.Children.Add(notice);
        }
        else
        {
            var avatar = Avatar(person, 22);
            avatar.HorizontalAlignment = HorizontalAlignment.Left;
            avatar.VerticalAlignment = VerticalAlignment.Center;
            var name = new TextBlock { Text = text, FontSize = 13, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            Grid.SetColumn(name, 1);
            grid.Children.Add(avatar);
            grid.Children.Add(name);
            if (change is not null) grid.Children.Add(change);
        }
        grid.Children.Add(timeText);

        var tile = new Border { Child = grid, Background = Clear, // lit only on hover: on a card, the page colour showed as a box
                                 CornerRadius = new CornerRadius(8), Padding = new Thickness(Inset, 0, 0, 0), Margin = new Thickness(0, 3, 0, 3) };
        if (open is not null)
        {
            var own = change?.Children.OfType<Button>().Cast<FrameworkElement>().ToArray() ?? [];
            tile = Pressable(tile, open, own);
        }
        if (automationName is { Length: > 0 }) Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, automationName);
        return new Parts(new Border { Child = tile, BorderBrush = Theme.B(p.Border) }, grid, timeText);
    }

    /// <summary>The name and change columns for a list <paramref name="width"/> wide (its own side padding included).</summary>
    public static (double Name, double Change) Widths(double width, double sidePadding)
    {
        var rest = width - sidePadding - Inset - AvatarColumn - TimeColumn;
        var name = Math.Clamp(Math.Round(rest - 300), 90, 170);
        return (name, Math.Max(120, Math.Round(rest - name)));
    }

    /// <summary>Under this much room for the name and the change together, a row takes two lines (a narrow card).</summary>
    private const double StackBelow = 330;

    /// <summary>
    /// Gives a kept row new column widths: the name's, and the change's pills refit. In a narrow column the row takes
    /// two lines (<see cref="StackBelow"/>): the name and the time on top, the change under the name with the whole
    /// width, so names and statuses show in full instead of cut to "Automatio…" and "N…".
    /// </summary>
    public static void Resize(Grid row, double name, double change)
    {
        row.ColumnDefinitions[1].Width = new GridLength(name);
        var stacked = name + change < StackBelow;
        if (stacked != (row.RowDefinitions.Count == 2))
        {
            row.RowDefinitions.Clear();
            if (stacked)
            {
                row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            row.Height = stacked ? double.NaN : Height - 6;
            row.Padding = stacked ? new Thickness(0, 6, 0, 8) : new Thickness(0);
        }
        Place(row);
        Fit(ChangeCell(row), stacked ? name + change + TimeColumn - 8 : change);
    }

    /// <summary>Puts a row's cells where its layout (one line or two) wants them; again after its change cell is replaced.</summary>
    public static void Place(Grid row)
    {
        var stacked = row.RowDefinitions.Count == 2;
        foreach (var cell in row.Children.OfType<FrameworkElement>())
        {
            if (cell is StackPanel change)
            {
                Grid.SetRow(change, stacked ? 1 : 0);
                Grid.SetColumn(change, stacked ? 1 : 2);
                Grid.SetColumnSpan(change, stacked ? 3 : 1);
                change.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
                change.Margin = new Thickness(0, stacked ? 6 : 0, 0, 0);
            }
            else if (cell is TextBlock name && Grid.GetColumn(name) == 1)
            {
                Grid.SetColumnSpan(name, stacked ? 2 : 1);
                name.FontWeight = stacked ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            }
            else if (cell is Border avatar && Grid.GetColumn(avatar) == 0)
                avatar.VerticalAlignment = stacked ? VerticalAlignment.Top : VerticalAlignment.Center;
        }
    }

    /// <summary>An empty change cell, for the third column.</summary>
    public static StackPanel Change()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(panel, 2);
        // The pills fit the room the column really has (a narrow card's is less than any estimate).
        // Only while it spans its column: on two lines it is as wide as its pills, and refitting to that shrank them to
        // "N…" (Resize gives a two-line row the whole width instead).
        panel.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width != e.PreviousSize.Width && panel.HorizontalAlignment == HorizontalAlignment.Stretch) Fit(panel, e.NewSize.Width);
        };
        return panel;
    }

    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush Clear = new(Microsoft.UI.Colors.Transparent);

    /// <summary>The row's change (its only StackPanel: the avatar is a Border, the name and time TextBlocks).</summary>
    public static StackPanel? ChangeCell(Grid row) => row.Children.OfType<StackPanel>().FirstOrDefault();

    /// <summary>A muted word or two before the pills ("Replied", "Priority").</summary>
    public static TextBlock Verb(string text) => new() { Text = text, FontSize = 13, Foreground = Theme.B(Theme.Current.Text2), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>
    /// Fills <paramref name="panel"/> with an optional verb, then <paramref name="from"/> → <paramref name="to"/> (from
    /// may be null: just the verb and to). The pills share the room left after the verb and the arrow.
    /// </summary>
    public static StackPanel FromTo(StackPanel panel, string? verb, FrameworkElement? from, FrameworkElement to)
    {
        if (verb is not null) panel.Children.Add(Verb(verb));
        if (from is not null)
        {
            panel.Children.Add(from);
            panel.Children.Add(new FontIcon { Glyph = "\uE72A", FontSize = 10, Foreground = Theme.B(Theme.Current.Text3), VerticalAlignment = VerticalAlignment.Center });
        }
        panel.Children.Add(to);
        var pills = panel.Children.OfType<FrameworkElement>().Where(c => PillText(c) is not null).ToList();
        panel.Tag = (Action<double>)(width =>
        {
            // The room left after the verb, the arrow and the gaps, shared by the pills, less each pill's own padding.
            var others = panel.Children.Except(pills).Sum(MeasuredWidth) + panel.Spacing * (panel.Children.Count - 1);
            var each = (width - others) / pills.Count;
            foreach (var pill in pills) FitPill(pill, Math.Min(140, each - Chrome(pill)));
        });
        return panel;
    }

    /// <summary>Status from → to as status pills; without a from, <paramref name="verb"/> then the new status.</summary>
    public static StackPanel Status(StackPanel panel, string? from, string to, string verb) =>
        FromTo(panel, from is { Length: > 0 } ? null : verb, from is { Length: > 0 } f ? StatusPill(f) : null, StatusPill(to));

    /// <summary>Shortens the change's pills for a column <paramref name="width"/> wide.</summary>
    public static void Fit(StackPanel? panel, double width) => (panel?.Tag as Action<double>)?.Invoke(width);

    public static double MeasuredWidth(UIElement element)
    {
        element.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return element.DesiredSize.Width;
    }

    /// <summary>Caps a pill's text at <paramref name="max"/> pixels (it ends in … past that).</summary>
    public static void FitPill(FrameworkElement pill, double max)
    {
        if (PillText(pill) is { } text) text.MaxWidth = Math.Max(24, Math.Floor(max));
    }

    /// <summary>The text inside a pill (the last one, after its icon); null for anything that isn't a pill.</summary>
    private static TextBlock? PillText(FrameworkElement pill) =>
        (pill is Button { Content: FrameworkElement c } ? c : pill) switch
        {
            Border { Child: TextBlock t } => t,
            Border { Child: Panel panel } => panel.Children.OfType<TextBlock>().LastOrDefault(),
            _ => null,
        };

    /// <summary>A pill's width around its text: padding, border, icon.</summary>
    private static double Chrome(FrameworkElement pill)
    {
        if (PillText(pill) is not { } text) return 0;
        var max = text.MaxWidth;
        text.MaxWidth = double.PositiveInfinity;
        var chrome = MeasuredWidth(pill) - MeasuredWidth(text);
        text.MaxWidth = max;
        return Math.Max(0, chrome);
    }

    /// <summary>A day heading above that day's rows ("TODAY", "YESTERDAY", "WED 3 DEC").</summary>
    public static TextBlock DayHead(string label)
    {
        var head = DescriptionView.Caps(label, Theme.Current.Text3);
        head.Margin = new Thickness(0, 16, 0, 6);
        return head;
    }
}
