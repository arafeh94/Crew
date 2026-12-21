using Crew.App.Services;
using Crew.Core.Ai;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.SettingsKit;

namespace Crew.App.Views;

/// <summary>
/// The Auto assign tab (an auto assign toast's More): who Jeff picked and how well they fit, how it scored every
/// person (a bar each, with the issues it was told about them), and everything else it was given — the issue, the
/// project in words, the open issues.
/// </summary>
internal static class AutoAssignPage
{
    public static UIElement Build(AutoAssign.Run run)
    {
        var p = Theme.Current;
        var page = new StackPanel { Spacing = 6, MaxWidth = 900, Padding = new Thickness(32, 24, 32, 40) }; // stretched to 900 at most: centred in a wide tab
        page.Children.Add(new TextBlock { Text = "Auto assign", FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) });
        page.Children.Add(new TextBlock
        {
            Text = (run.Issue.Key is { } key ? key + " · " : "New issue · ") + run.Issue.Title.Trim(),
            FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text2),
        });

        // The pick.
        page.Children.Add(SectionLabel("Jeff's pick"));
        page.Children.Add(Group(run.Pick is { } pick
            ? Line(PeopleNames.Of(pick.Member), $"{pick.Fit} · {Percent(pick.Confidence)}", accent: true)
            : Line("Nobody", "Jeff didn't name anyone on the team", accent: false)));

        // Everyone, ranked.
        page.Children.Add(SectionLabel(run.Final is null ? "How Jeff scored each person" : "How each person scored"));
        var ranking = run.Ranking;
        var top = ranking.Count > 0 ? Math.Max(ranking[0].Probability, 0.0001) : 1;
        page.Children.Add(Group([.. ranking.Select(r => Person(r.Candidate, r.Probability, top, r.Candidate.Member == run.Pick?.Member))]));
        page.Children.Add(Help(run.Final is null
            ? $"The {ranking.Count} most recently active people, each described by their latest issues. The scores add up to 100%."
            : $"The {ranking.Count} most recently active people, each described by their latest issues. Jeff's scores are weighed with "
              + $"the team's history: how often each person holds the role, and beside whom in the issue's other roles. The scores add up to 100%."));

        // What Jeff was given.
        page.Children.Add(SectionLabel("What Jeff was given"));
        page.Children.Add(Group(
            Block("Issue", $"{run.Issue.Title.Trim()}{(run.Issue.Type is { Length: > 0 } t ? $" ({t})" : "")}\n\n{(run.Issue.Description.Trim() is { Length: > 0 } d ? d : "No description.")}"),
            Block("Position", run.Issue.Position + (run.Issue.People is { Count: > 0 } people
                ? "\n\nAlready on the issue:\n" + string.Join("\n", people.Select(p => $"{p.Key}: {p.Value}"))
                : "")),
            Block("Project", run.Project),
            Block($"Open issues ({run.OpenIssues.Count})", run.OpenIssues.Count == 0 ? "None." : string.Join("\n", run.OpenIssues))));
        page.Children.Add(Help($"Asked {run.At:ddd d MMM, HH:mm} · {AutoAssign.Function}"));

        return new ScrollViewer { Content = WindowHelpers.Centred(page), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>The Auto epic tab: the epic Jeff picked, how it scored every epic, and what it was given.</summary>
    public static UIElement Build(AutoParent.Run run)
    {
        var p = Theme.Current;
        var page = new StackPanel { Spacing = 6, MaxWidth = 900, Padding = new Thickness(32, 24, 32, 40) }; // stretched to 900 at most: centred in a wide tab
        page.Children.Add(new TextBlock { Text = "Auto epic", FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) });
        page.Children.Add(new TextBlock
        {
            Text = (run.Issue.Key is { } key ? key + " · " : "New issue · ") + run.Issue.Title.Trim(),
            FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text2),
        });

        page.Children.Add(SectionLabel("Jeff's pick"));
        page.Children.Add(Group(run.Pick is { } pick
            ? Line($"{pick.Epic.Key}  {pick.Epic.Title}", $"{pick.Fit} · {Percent(pick.Confidence)}", accent: true)
            : Line("No epic", "Jeff didn't name one", accent: false)));

        page.Children.Add(SectionLabel("How Jeff scored each epic"));
        var ranking = run.Ranking;
        var top = ranking.Count > 0 ? Math.Max(ranking[0].Probability, 0.0001) : 1;
        page.Children.Add(Group([.. ranking.Select(r => Bar($"{r.Epic.Key}  {r.Epic.Title}", r.Probability, top, r.Epic == run.Pick?.Epic, null))]));
        page.Children.Add(Help($"{ranking.Count} epics from {run.From}, given to Jeff by title only. The scores add up to 100%."));

        page.Children.Add(SectionLabel("What Jeff was given"));
        page.Children.Add(Group(
            Block("Issue", $"{run.Issue.Title.Trim()}{(run.Issue.Type is { Length: > 0 } t ? $" ({t})" : "")}\n\n{(run.Issue.Description.Trim() is { Length: > 0 } d ? d : "No description.")}"),
            Block($"Epics ({run.Epics.Count})", string.Join("\n", run.Keys.Select(k => $"{k.Key}: {k.Value.Title}")))));
        page.Children.Add(Help($"Asked {run.At:ddd d MMM, HH:mm} · {AutoParent.Function}"));
        return new ScrollViewer { Content = WindowHelpers.Centred(page), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private static string Percent(double v) => AutoUi.Percent(v);

    /// <summary>A row with a title on the left and a value on the right.</summary>
    private static UIElement Line(string title, string value, bool accent)
    {
        var p = Theme.Current;
        var grid = new Grid { Padding = new Thickness(18, 14, 18, 14), ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center });
        var right = new TextBlock { Text = value, FontSize = 14, Foreground = Theme.B(accent ? p.AccentText : p.Text2), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>One person: their score row, and the issue titles Jeff was told about them behind a toggle.</summary>
    private static UIElement Person(AutoAssign.Candidate c, double probability, double top, bool picked) =>
        Bar(PeopleNames.Of(c.Member), probability, top, picked, c.Recent.Select(i => (i.Key, i.Summary.Trim())).ToList());

    /// <summary>
    /// A scored row: the name (the pick's with the lightning), a bar for the score (the pick's in the accent), the score;
    /// with <paramref name="issues"/>, a "Show N issues" toggle under it opens them as key and title. The pick's row has
    /// the picked mark (<see cref="WindowHelpers.PickedMark"/>, as the lists that keep a picked row).
    /// </summary>
    private static UIElement Bar(string title, double probability, double top, bool picked, IReadOnlyList<(string Key, string Title)>? issues)
    {
        var row = ScoreRow(title, probability, top, picked, issues);
        if (!picked) return row;
        var mark = WindowHelpers.PickedMark(radius: 0); // full width in its card, as the row's tint was
        mark.Visibility = Visibility.Visible;
        return new Grid { Children = { mark, row } };
    }

    private static StackPanel ScoreRow(string title, double probability, double top, bool picked, IReadOnlyList<(string Key, string Title)>? issues)
    {
        var p = Theme.Current;
        var head = new Grid { ColumnSpacing = 16 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = picked ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis });
        if (picked) name.Children.Add(new FontIcon { Glyph = "\uE945", FontSize = 12, Foreground = Theme.B(p.AccentText) });
        head.Children.Add(name);

        var track = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(3), Background = Theme.B(p.Card2) };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(probability / top, 0.0001), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - probability / top, 0.0001), GridUnitType.Star) });
        track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Theme.B(picked ? p.Accent : p.Text3) });
        Grid.SetColumn(track, 1);
        head.Children.Add(track);

        var score = new TextBlock { Text = Percent(probability), FontSize = 13, FontWeight = picked ? FontWeights.SemiBold : FontWeights.Normal, TextAlignment = TextAlignment.Right, Foreground = Theme.B(picked ? p.AccentText : p.Text2), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(score, 2);
        head.Children.Add(score);

        var row = new StackPanel { Spacing = 4, Padding = new Thickness(18, 12, 18, 10), Children = { head } };
        if (issues is null) return row;
        if (issues.Count == 0)
        {
            row.Children.Add(new TextBlock { Text = "No issues yet.", FontSize = 12, Foreground = Theme.B(p.Text3) });
            return row;
        }

        // The issues, folded: a key column and the title, as Jeff read them (titles only).
        var list = new Grid { ColumnSpacing = 14, RowSpacing = 5, Margin = new Thickness(0, 6, 0, 4), Visibility = Visibility.Collapsed };
        list.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        list.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var n = 0; n < issues.Count; n++)
        {
            list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var key = new TextBlock { Text = issues[n].Key, FontSize = 12, Foreground = Theme.B(p.Text3), FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas") };
            var text = new TextBlock { Text = issues[n].Title, FontSize = 13, Foreground = Theme.B(p.Text2), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Grid.SetRow(key, n);
            Grid.SetRow(text, n);
            Grid.SetColumn(text, 1);
            list.Children.Add(key);
            list.Children.Add(text);
        }
        var label = new TextBlock { Text = $"Show {issues.Count} issues", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var chevron = new FontIcon { Glyph = "\uE70D", FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
        var toggle = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { label, chevron } },
            Padding = new Thickness(6, 2, 6, 3),
            Margin = new Thickness(-6, 0, 0, 0),
            MinHeight = 0,
        };
        WindowHelpers.Style(toggle, WindowHelpers.ButtonKind.Text);
        toggle.Click += (_, _) =>
        {
            var open = list.Visibility == Visibility.Collapsed;
            list.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            label.Text = open ? "Hide issues" : $"Show {issues.Count} issues";
            chevron.Glyph = open ? "\uE70E" : "\uE70D";
        };
        row.Children.Add(toggle);
        row.Children.Add(list);
        return row;
    }

    /// <summary>A titled block of plain text (selectable, so it can be copied).</summary>
    private static UIElement Block(string title, string text)
    {
        var p = Theme.Current;
        return new StackPanel
        {
            Spacing = 6,
            Padding = new Thickness(18, 12, 18, 12),
            Children =
            {
                new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text2) },
                new TextBlock { Text = text, FontSize = 13, LineHeight = 20, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Theme.B(p.Text1) },
            },
        };
    }
}
