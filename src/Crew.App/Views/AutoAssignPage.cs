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
        var page = new StackPanel { Spacing = 6, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(32, 24, 32, 40) };
        page.Children.Add(new TextBlock { Text = "Auto assign", FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) });
        page.Children.Add(new TextBlock
        {
            Text = (run.Issue.Key is { } key ? key + " · " : "New issue · ") + run.Issue.Title.Trim(),
            FontSize = 14, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text2),
        });

        // The pick.
        page.Children.Add(SectionLabel("Jeff's pick"));
        page.Children.Add(Group(run.Pick is { } pick
            ? Line(pick.Member.DisplayName, $"{pick.Fit} · {Percent(pick.Confidence)}", accent: true)
            : Line("Nobody", "Jeff didn't name anyone on the team", accent: false)));

        // Everyone, ranked.
        page.Children.Add(SectionLabel("How Jeff scored each person"));
        var ranking = run.Ranking;
        var top = ranking.Count > 0 ? Math.Max(ranking[0].Probability, 0.0001) : 1;
        page.Children.Add(Group([.. ranking.Select(r => Person(r.Candidate, r.Probability, top, r.Candidate.Member == run.Pick?.Member))]));
        page.Children.Add(Help($"The {ranking.Count} most recently active people, each described by their latest issues. The scores add up to 100%."));

        // What Jeff was given.
        page.Children.Add(SectionLabel("What Jeff was given"));
        page.Children.Add(Group(
            Block("Issue", $"{run.Issue.Title.Trim()}{(run.Issue.Type is { Length: > 0 } t ? $" ({t})" : "")}\n\n{(run.Issue.Description.Trim() is { Length: > 0 } d ? d : "No description.")}"),
            Block("Project", run.Project),
            Block($"Open issues ({run.OpenIssues.Count})", run.OpenIssues.Count == 0 ? "None." : string.Join("\n", run.OpenIssues))));
        page.Children.Add(Help($"Asked {run.At:ddd d MMM, HH:mm} · {AutoAssign.Function}"));

        return new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>The Auto epic tab: the epic Jeff picked, how it scored every epic, and what it was given.</summary>
    public static UIElement Build(AutoParent.Run run)
    {
        var p = Theme.Current;
        var page = new StackPanel { Spacing = 6, MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(32, 24, 32, 40) };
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
        return new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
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

    /// <summary>One person: name, a bar for their score (the pick's in the accent), the score, and their latest issues.</summary>
    private static UIElement Person(AutoAssign.Candidate c, double probability, double top, bool picked) =>
        Bar(c.Member.DisplayName, probability, top, picked,
            c.Recent.Count == 0 ? "No issues." : string.Join("\n", c.Recent.Select(i => $"{i.Key} · {i.Status} · {i.Summary}")));

    /// <summary>A scored row: the name, a bar for the score (the pick's in the accent), the score, and details under it.</summary>
    private static UIElement Bar(string title, double probability, double top, bool picked, string? details)
    {
        var p = Theme.Current;
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        name.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = picked ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis });
        if (picked) name.Children.Add(new FontIcon { Glyph = "", FontSize = 12, Foreground = Theme.B(p.AccentText) });
        head.Children.Add(name);

        var track = new Grid { Height = 8, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(4), Background = Theme.B(p.Card2) };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(probability / top, 0.0001), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - probability / top, 0.0001), GridUnitType.Star) });
        track.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = Theme.B(picked ? p.Accent : p.Text3) });
        Grid.SetColumn(track, 1);
        head.Children.Add(track);

        var score = new TextBlock { Text = Percent(probability), FontSize = 13, TextAlignment = TextAlignment.Right, Foreground = Theme.B(picked ? p.AccentText : p.Text2), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(score, 2);
        head.Children.Add(score);

        var row = new StackPanel { Spacing = 6, Padding = new Thickness(18, 12, 18, 12), Children = { head } };
        if (details is not null)
            row.Children.Add(new TextBlock { Text = details, FontSize = 12, LineHeight = 18, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text3) });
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
