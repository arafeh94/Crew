using Crew.App.Services;
using Crew.Core.Board;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The issue's due date (Jira's Due date): one line under the title ("Due Fri, Dec 11 · in 2 days") and a Due date
/// tile in Details, two rows like the others. A click on either opens the shared due-date menu (<see cref="DueMenu"/>);
/// the change Jira accepted comes back through the issue hub and both show it in place.
/// </summary>
public sealed partial class IssuePage
{
    private DueMenu? _dueMenuShared;
    private readonly FontIcon _dueLineIcon = new() { Glyph = "\uE787", FontSize = 12 };
    private readonly TextBlock _dueLineDate = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _dueLineAfter = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private (FontIcon Icon, Microsoft.UI.Xaml.Documents.Run Date, Microsoft.UI.Xaml.Documents.Run After)? _dueTile;
    private bool _dueSaving;

    private DueMenu DueMenuFor()
    {
        if (_dueMenuShared is not null) return _dueMenuShared;
        var menu = new DueMenu(() => _ctx?.Issue.Due, clearable: true);
        menu.Picked += async due =>
        {
            if (_dueSaving || due == _ctx?.Issue.Due) return;
            _dueSaving = true;
            try
            {
                await _host.SetDueAsync(_key, due, CancellationToken.None);
                WindowHelpers.Toast(_title, due is { } d ? $"Due {Deadline.Long(d)}" : "Due date cleared");
            }
            catch (Exception ex) { Failed("Couldn't set the due date: " + ex.Message); }
            finally { _dueSaving = false; }
        };
        return _dueMenuShared = menu;
    }

    /// <summary>The line under the title: the due date and how far off; "Set a due date" when there is none.</summary>
    private UIElement DueLine()
    {
        _dueLineIcon.VerticalAlignment = VerticalAlignment.Center;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _dueLineIcon, _dueLineDate, _dueLineAfter } };
        var holder = new Border
        {
            Background = Theme.B(P.Card, 0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 3, 8, 4),
            Margin = new Thickness(-6, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = row,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(holder, "Due date. Change");
        ShowDueDate(_ctx?.Issue.Due ?? _preview?.Due);
        return Pressable(holder, () => DueMenuFor().ShowAt(holder));
    }

    /// <summary>Details' Due date tile: the label, then the date with how far off after it.</summary>
    private Border DueTile(DateOnly? due)
    {
        // One line in a star column: a narrow tile (the side panel) trims it with "\u2026" instead of cutting "today" off.
        var icon = new FontIcon { Glyph = "\uE787", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        var date = new Microsoft.UI.Xaml.Documents.Run { FontWeight = FontWeights.SemiBold };
        var after = new Microsoft.UI.Xaml.Documents.Run { FontSize = 12.5 };
        var line = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, Inlines = { date, after } };
        var value = new Grid { ColumnSpacing = 8 };
        value.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        value.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(line, 1);
        value.Children.Add(icon);
        value.Children.Add(line);
        var tile = Tile("Due date", value);
        _dueTile = (icon, date, after);
        ShowDueDate(due);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, "Due date. Change");
        return Pressable(tile, () => DueMenuFor().ShowAt(tile));
    }

    /// <summary>Shows the due date in the line under the title and in the tile (when drawn): text and colour only.</summary>
    private void ShowDueDate(DateOnly? due)
    {
        var today = Deadline.Today(DateTimeOffset.Now);
        string date, after, hex;
        if (due is { } d)
        {
            date = Deadline.Long(d);
            after = Deadline.After(d, today);
            hex = Theme.Due(Deadline.Tone(d, today));
        }
        else (date, after, hex) = ("", "", P.Text3);

        _dueLineDate.Text = due is null ? "Set a due date" : "Due " + date;
        _dueLineDate.FontWeight = due is null ? FontWeights.Normal : FontWeights.SemiBold;
        _dueLineDate.Foreground = Theme.B(due is null ? P.Text3 : P.Text1);
        _dueLineAfter.Text = after;
        _dueLineAfter.Foreground = Theme.B(hex);
        _dueLineIcon.Foreground = Theme.B(due is null ? P.Text3 : P.Text2);

        if (_dueTile is { } t)
        {
            // Short in the tile: "Dec 3 · Late 6d" (the board's words), the long form stays on the line under the title.
            t.Date.Text = due is { } dd ? Deadline.Short(dd) : "None";
            t.Date.Foreground = Theme.B(due is null ? P.Text3 : P.Text1);
            t.After.Text = due is { } da ? "  ·  " + Deadline.Board(da, today) : "";
            t.After.Foreground = Theme.B(hex);
            t.Icon.Foreground = Theme.B(due is null ? P.Text3 : P.Text2);
        }
    }
}
