using System.Globalization;
using Crew.App.Services;
using Crew.Core.Reports;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A made month as a dashboard: the team overview (five numbers, finished vs waiting
/// per person, highlights), then By member: the people on the left, the picked person's numbers, AI summary and
/// scored tasks on the right (click a title for its overview, a key to open it, the score to change it).
/// </summary>
public sealed partial class ReportsPage
{
    private static readonly SavedWidth PeopleWidth = new("reports-people-width.txt");

    /// <summary>The person shown under By member (account id); the top scorer when none was picked.</summary>
    private string? _member;

    /// <summary>Set by a click in the overview: the next render scrolls to By member.</summary>
    private bool _scrollToMember;

    private static string Points => Theme.Current.Info;

    /// <summary>
    /// Five score steps, coloured from the theme chosen in Settings: tiny (0-2) muted, then the theme's info,
    /// success, warning and accent colours as the work gets bigger.
    /// </summary>
    private static (string Name, int From, int To, string Color)[] Steps =>
    [
        ("Tiny", 0, 2, Theme.Current.Text3),
        ("Small", 3, 4, Theme.Current.Info),
        ("Medium", 5, 6, Theme.Current.Success),
        ("Large", 7, 8, Theme.Current.Warning),
        ("Huge", 9, 10, Theme.Current.Accent),
    ];

    private static string ScoreColor(int score) => Steps.First(s => score >= s.From && score <= s.To || s.To == 10).Color;

    /// <summary>A score in its step's colour: tinted fill, coloured border and number ("–" when unscored).</summary>
    internal static Border ScoreChip(int? score, double width, double height)
    {
        var color = score is { } v ? ScoreColor(Math.Clamp(v, 0, 10)) : Theme.Current.Text3;
        return new Border
        {
            Width = width, Height = height, CornerRadius = new CornerRadius(5),
            Background = score is null ? Brush("CrewChipBackground") : Theme.Soft(color),
            BorderBrush = Theme.B(color, 0x99),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = score?.ToString() ?? "–",
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Theme.B(score is null ? Theme.Current.Text3 : color),
            },
        };
    }
    private static string Waiting => Theme.Current.Warning;

    private void RenderReport(StackPanel panel, MonthReport report)
    {

        var members = report.Members;
        var finished = report.Ranked.Where(m => m.Sum > 0).ToList();
        var scored = members.SelectMany(m => m.Items).Where(i => i.Score is not null).ToList();
        var points = members.Sum(m => m.Sum);
        var inReview = members.Sum(m => m.InReview);
        var onlyReview = members.Count(m => m.Sum == 0 && m.InReview > 0);
        var toCheck = members.SelectMany(m => m.Items).Count(i => i.Estimated);

        panel.Children.Add(SectionTitle("Team overview", $"{members.Count} members · {Range(report)}"));
        panel.Children.Add(Tiles(
            Tile("Points scored", points.ToString(), $"across {finished.Count} {(finished.Count == 1 ? "person" : "people")}"),
            Tile("Tasks finished", report.TaskCount.ToString(), scored.Count == 0 ? null : $"avg score {scored.Average(i => i.Score!.Value):0.0}"),
            Tile("In review or QA", inReview.ToString(), inReview + report.TaskCount == 0 ? null : $"{100 * inReview / (inReview + report.TaskCount)}% of open + done work"),
            Tile("People with finished work", finished.Count.ToString(), onlyReview == 0 ? null : $"{onlyReview} only have work in review", of: members.Count),
            Tile("Scores to check", toCheck.ToString(), "scored from the title only", accent: toCheck > 0 ? Waiting : null)));

        var row = new Grid { ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var bars = Card(FinishedVsWaiting(report));
        var highlights = Card(Highlights(report));
        Grid.SetColumn(highlights, 1);
        row.Children.Add(bars);
        row.Children.Add(highlights);
        panel.Children.Add(row);

        var byTitle = SectionTitle("By member", "Pick someone to see their tasks");
        panel.Children.Add(byTitle);
        // Picked from the overview: scroll down so "By member" is at the top, with that person shown.
        if (_scrollToMember && byTitle is FrameworkElement target)
        {
            _scrollToMember = false;
            void Go(object _, RoutedEventArgs __)
            {
                target.Loaded -= Go;
                target.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, VerticalOffset = -16, AnimationDesired = true });
            }
            target.Loaded += Go;
        }
        var by = new Grid { ColumnSpacing = 16 };
        // The people's column: drag its right edge to resize it (ResizeGrip.LeftColumn, as every list beside its content).
        var people = new ColumnDefinition { Width = ResizeGrip.ColumnWidth(PeopleWidth, 320, 220, 560) };
        by.ColumnDefinitions.Add(people);
        by.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var peopleGrip = ResizeGrip.LeftColumn(by, () => people, PeopleWidth, 220, 560, 420, "Resize the people list");
        peopleGrip.Margin = new Thickness(0, 0, -12, 0); // in the middle of the gap between the columns
        var shown = members.FirstOrDefault(m => m.AccountId == _member) ?? finished.FirstOrDefault() ?? members.FirstOrDefault();
        var list = Card(MemberList(report, shown));
        list.Padding = new Thickness(8, 12, 8, 8);
        list.VerticalAlignment = VerticalAlignment.Top;
        by.Children.Add(list);
        if (shown is not null)
        {
            var detail = Card(MemberDetail(report, shown, finished));
            detail.Padding = new Thickness(24);
            detail.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(detail, 1);
            by.Children.Add(detail);
        }
        panel.Children.Add(by);
    }

    /// <summary>"Dec 1–2" while the month is still going (made part way), else the whole month.</summary>
    private static string Range(MonthReport r)
    {
        var first = new DateTime(r.Year, r.Month, 1);
        var last = r.Partial ? r.GeneratedAt.ToLocalTime().Date : first.AddMonths(1).AddDays(-1);
        if (last < first) last = first;
        return $"{first.ToString("MMM", CultureInfo.InvariantCulture)} {first.Day}–{last.Day}";
    }

    private static UIElement SectionTitle(string title, string note) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Spacing = 12,
        Margin = new Thickness(0, 12, 0, 0),
        Children =
        {
            Text(title, "SubtitleTextBlockStyle"),
            new TextBlock { Text = note, Foreground = Theme.B(Theme.Current.Text3), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3) },
        },
    };

    /// <summary>Equal tiles side by side.</summary>
    private static Grid Tiles(params UIElement[] tiles)
    {
        var g = new Grid { ColumnSpacing = 12 };
        for (var i = 0; i < tiles.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn((FrameworkElement)tiles[i], i);
            g.Children.Add(tiles[i]);
        }
        return g;
    }

    /// <summary>A number tile: label, big value (with "of N"), a line under it.</summary>
    private static Border Tile(string label, string value, string? under, int? of = null, string? accent = null)
    {
        var number = new TextBlock { FontSize = 30, FontWeight = FontWeights.SemiBold };
        number.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = value, Foreground = accent is null ? Theme.B(Theme.Current.Text1) : Theme.B(accent) });
        if (of is { } total) number.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $" of {total}", FontSize = 15, FontWeight = FontWeights.Normal, Foreground = Theme.B(Theme.Current.Text2) });
        var stack = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = label, Foreground = Theme.B(Theme.Current.Text2), TextTrimming = TextTrimming.CharacterEllipsis }, number } };
        if (under is not null) stack.Children.Add(new TextBlock { Text = under, FontSize = 13, Foreground = Theme.B(Theme.Current.Text3), TextTrimming = TextTrimming.CharacterEllipsis });
        var card = Card(stack);
        card.Padding = new Thickness(20, 16, 20, 16);
        return card;
    }

    // ---- Finished vs waiting ----

    private UIElement FinishedVsWaiting(MonthReport report)
    {
        var panel = new StackPanel { Spacing = 4 };
        var head = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = "Finished vs waiting", FontWeight = FontWeights.SemiBold, FontSize = 16 });
        var legend = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 16,
            Children = { Legend(Theme.B(Points), "Points finished"), Legend(Stripes(), "Tasks in review") },
        };
        Grid.SetColumn(legend, 1);
        head.Children.Add(legend);
        panel.Children.Add(head);

        var people = report.Members.OrderByDescending(m => m.Sum).ThenByDescending(m => m.InReview).ThenBy(m => m.Name).ToList();
        if (people.Count == 0) panel.Children.Add(Text("No finished work this month.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        var maxPoints = people.Count == 0 ? 1 : Math.Max(1, people.Max(m => m.Sum));
        var maxReview = people.Count == 0 ? 1 : Math.Max(1, people.Max(m => m.InReview));
        // Both bars share one scale per kind: the longest is the most points (or the most waiting).
        foreach (var m in people)
        {
            var row = new Grid { ColumnSpacing = 16, Padding = new Thickness(10, 8, 10, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { Avatar(m.Name, 26), new TextBlock { Text = m.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150 } },
            });
            var barsCol = new StackPanel { Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
            if (m.Sum > 0) barsCol.Children.Add(Bar(m.Sum, maxPoints, Theme.B(Points)));
            if (m.InReview > 0) barsCol.Children.Add(Bar(m.InReview, maxReview, Stripes()));
            Grid.SetColumn(barsCol, 1);
            row.Children.Add(barsCol);
            var numbers = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = $"{m.Sum} pts", HorizontalAlignment = HorizontalAlignment.Right, FontSize = 13 },
                    new TextBlock { Text = $"{m.InReview} in review", HorizontalAlignment = HorizontalAlignment.Right, FontSize = 13, Foreground = Theme.B(Waiting) },
                },
            };
            if (m.Hours is { } h) // time on the Teams clock that month
                numbers.Children.Add(new TextBlock { Text = $"{h:0.#} h worked", HorizontalAlignment = HorizontalAlignment.Right, FontSize = 13, Foreground = Theme.B(Theme.Current.Text3) });
            Grid.SetColumn(numbers, 2);
            row.Children.Add(numbers);
            // No selection here: a click picks the person under By member and scrolls there.
            var box = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Child = row,
            };
            var id = m.AccountId;
            Pressable(box, () => { _member = id; _scrollToMember = true; ShowMonth(report.Year, report.Month); });
            panel.Children.Add(box);
        }
        return panel;
    }

    private static UIElement Legend(Brush swatch, string label) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        Children =
        {
            new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(2), Background = swatch, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = label, FontSize = 13, Foreground = Theme.B(Theme.Current.Text2) },
        },
    };

    /// <summary>A rounded bar <paramref name="value"/>/<paramref name="max"/> of the row's width.</summary>
    private static UIElement Bar(int value, int max, Brush fill)
    {
        var g = new Grid { Height = 9 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(value, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, max - value), GridUnitType.Star) });
        g.Children.Add(new Border { Background = fill, CornerRadius = new CornerRadius(4.5) });
        return g;
    }

    /// <summary>
    /// The waiting colour, solid. (It was diagonal stripes: a repeating LinearGradientBrush, which WinUI drew by
    /// dimming the whole page while one was on screen.)
    /// </summary>
    private static Brush Stripes() => Theme.B(Waiting);

    // ---- Highlights ----

    private UIElement Highlights(MonthReport report)
    {
        var panel = new StackPanel { Spacing = 0 };
        panel.Children.Add(new TextBlock { Text = "Highlights", FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 0, 0, 12) });

        var biggest = report.Members.SelectMany(m => m.Items.Select(i => (m, i))).Where(x => x.i.Score is not null)
            .OrderByDescending(x => x.i.Score).FirstOrDefault();
        if (biggest.i is { } big)
            panel.Children.Add(Highlight("\uE735", Points, "Biggest finished task", big.Title,
                Line($"{biggest.m.Name} · ", big.Keys, $" · {big.Score} pts")));

        var waiting = report.Members.OrderByDescending(m => m.InReview).FirstOrDefault(m => m.InReview > 0);
        if (waiting is not null)
        {
            var only = report.Members.Where(m => m.Sum == 0 && m.InReview > 0).Select(m => m.Name.Split(' ')[0]).ToList();
            panel.Children.Add(Highlight("\uE916", Waiting, "Most waiting in review", $"{waiting.Name} has {waiting.InReview} task{(waiting.InReview == 1 ? "" : "s")} in review",
                only.Count == 0 ? null : Plain($"{Join(only)} {(only.Count == 1 ? "has" : "have")} only review work so far")));
        }

        // The scored work by size, in the five score colours.
        var scores = report.Members.SelectMany(m => m.Items).Where(i => i.Score is not null).Select(i => i.Score!.Value).ToList();
        if (scores.Count > 0)
        {
            var mix = new Grid { ColumnSpacing = 3, Height = 8, Margin = new Thickness(0, 6, 0, 6) };
            var counts = new List<string>();
            foreach (var step in Steps)
            {
                var n = scores.Count(s => s >= step.From && s <= step.To);
                counts.Add($"{step.Name} {n}");
                if (n == 0) continue;
                mix.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(n, GridUnitType.Star) });
                var seg = new Border { Background = Theme.B(step.Color), CornerRadius = new CornerRadius(4) };
                Grid.SetColumn(seg, mix.ColumnDefinitions.Count - 1);
                mix.Children.Add(seg);
            }
            var body = new StackPanel { Children = { mix, Plain(string.Join(" · ", counts)) } };
            panel.Children.Add(Highlight("\uE80A", Theme.Current.Success, "Task size mix (scored tasks shown)", null, body, last: true));
        }
        if (panel.Children.Count == 1) panel.Children.Add(Text("Nothing scored yet.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        return panel;
    }

    private static string Join(IReadOnlyList<string> names) =>
        names.Count <= 1 ? string.Concat(names) : string.Join(", ", names.Take(names.Count - 1)) + ", " + names[^1];

    private static TextBlock Plain(string text) => new() { Text = text, FontSize = 13, Foreground = Theme.B(Theme.Current.Text2), TextWrapping = TextWrapping.Wrap };

    /// <summary>"Name · KEY-1 · 6 pts" with the keys as links that open the issue in Crew.</summary>
    private static TextBlock Line(string before, IReadOnlyList<string> keys, string after)
    {
        var t = Plain("");
        t.Inlines.Clear();
        t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = before });
        for (var k = 0; k < keys.Count; k++)
        {
            if (k > 0) t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = " · " });
            t.Inlines.Add(KeyLink(keys[k]));
        }
        t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = after });
        return t;
    }

    private static Microsoft.UI.Xaml.Documents.Hyperlink KeyLink(string key)
    {
        var link = new Microsoft.UI.Xaml.Documents.Hyperlink { UnderlineStyle = Microsoft.UI.Xaml.Documents.UnderlineStyle.None, Foreground = Theme.B(Points) };
        link.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = key });
        link.Click += (_, _) => App.OpenIssue(key);
        return link;
    }

    private static UIElement Highlight(string glyph, string color, string label, string? title, UIElement? under, bool last = false)
    {
        var icon = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(6),
            Background = Theme.Soft(color),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Theme.B(color) },
        };
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = Theme.B(Theme.Current.Text3) });
        if (title is not null) text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (under is not null) text.Children.Add(under);
        var row = new Grid { ColumnSpacing = 14, Padding = new Thickness(0, 10, 0, 12) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        row.Children.Add(icon);
        row.Children.Add(text);
        return new Border
        {
            BorderBrush = Brush("CrewDivider"),
            BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1),
            Child = row,
        };
    }

    // ---- By member ----

    private UIElement MemberList(MonthReport report, MemberReport? shown)
    {
        var panel = new StackPanel { Spacing = 2 };
        var finished = report.Ranked.Where(m => m.Sum > 0).ToList();
        var nothing = report.Members.Where(m => m.Sum == 0).OrderByDescending(m => m.InReview).ThenBy(m => m.Name).ToList();
        if (finished.Count > 0)
        {
            panel.Children.Add(GroupLabel($"Finished work · {finished.Sum(m => m.Sum)} pts"));
            foreach (var m in finished)
                panel.Children.Add(MemberRow(report, m, ReferenceEquals(m, shown),
                    $"{m.Tasks} task{(m.Tasks == 1 ? "" : "s")}" + (m.InReview > 0 ? $" · {m.InReview} in review" : "")));
        }
        if (nothing.Count > 0)
        {
            if (finished.Count > 0) panel.Children.Add(new Border { Height = 1, Background = Brush("CrewDivider"), Margin = new Thickness(8, 8, 8, 4) });
            panel.Children.Add(GroupLabel("Nothing finished yet"));
            foreach (var m in nothing)
                panel.Children.Add(MemberRow(report, m, ReferenceEquals(m, shown), "Nothing finished" + (m.InReview > 0 ? $" · {m.InReview} in review" : "")));
        }
        return panel;
    }

    private static UIElement GroupLabel(string text) => new TextBlock
    {
        Text = text,
        FontSize = 13,
        Foreground = Theme.B(Theme.Current.Text3),
        Margin = new Thickness(12, 4, 12, 6),
    };

    private Border MemberRow(MonthReport report, MemberReport m, bool on, string under)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 9, 14, 9) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(Avatar(m.Name, 34));
        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = m.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = under, FontSize = 13, Foreground = Theme.B(Theme.Current.Text3), TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var sum = new TextBlock { Text = m.Sum.ToString(), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.B(m.Sum > 0 ? Theme.Current.Text1 : Theme.Current.Text3) };
        Grid.SetColumn(sum, 2);
        row.Children.Add(sum);
        // The picked person: a lit row with an accent mark on the left.
        var mark = new Border { Width = 3, CornerRadius = new CornerRadius(2), Background = on ? Theme.B(Points) : null, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 10) };
        var box = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = on ? Brush("CrewChipBackground") : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = new Grid { Children = { row, mark } },
        };
        var id = m.AccountId;
        Pressable(box, () => { _member = id; ShowMonth(report.Year, report.Month); });
        return box;
    }

    private UIElement MemberDetail(MonthReport report, MemberReport m, List<MemberReport> finished)
    {
        var panel = new StackPanel { Spacing = 20 };
        var rank = finished.IndexOf(m);
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        head.Children.Add(Avatar(m.Name, 56));
        head.Children.Add(new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = m.Name, FontSize = 24, FontWeight = FontWeights.SemiBold },
                new TextBlock
                {
                    Text = rank >= 0 ? $"#{rank + 1} of {finished.Count} this month" : m.InReview > 0 ? "Nothing finished yet · work in review" : "Nothing finished this month",
                    Foreground = Theme.B(Theme.Current.Text3),
                },
            },
        });
        panel.Children.Add(head);

        var scored = m.Items.Where(i => i.Score is not null).ToList();
        var teamAvg = finished.Count == 0 ? 0 : finished.Average(x => x.Sum);
        panel.Children.Add(Tiles(
            Tile("Points", m.Sum.ToString(), finished.Count == 0 ? null : $"team avg {teamAvg:0.#}"),
            Tile("Tasks finished", m.Tasks.ToString(), null),
            Tile("Avg score", scored.Count == 0 ? "–" : m.Average.ToString("0.0", CultureInfo.InvariantCulture), "per item"),
            // Time on the Teams clock that month (Settings → Microsoft), with the points it turned into.
            Tile("Hours worked", m.Hours is { } h ? h.ToString("0.#", CultureInfo.InvariantCulture) : "–",
                m.Hours is > 0 and var hrs ? $"{m.Sum / hrs:0.##} pts per hour" : m.Hours is null ? "not on the Teams clock" : "no time clocked")));

        if (m.Note is { Length: > 0 } note)
        {
            panel.Children.Add(new Border
            {
                Background = Theme.Soft(Points),
                BorderBrush = Theme.B(Points, 0x55),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(20, 14, 20, 16),
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = "✦ AI summary", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Points) },
                        new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap },
                    },
                },
            });
        }

        if (m.Items.Count == 0) return panel;
        var tasks = new StackPanel();
        tasks.Children.Add(new TextBlock { Text = "Finished tasks", FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 0, 0, 8) });
        // Highest first; the index is the item's place in the saved report (changing the score needs it).
        foreach (var (item, index) in m.Items.Select((it, i) => (it, i)).OrderByDescending(x => x.it.Score ?? -1))
            tasks.Children.Add(TaskRow(report, m, item, index));
        tasks.Children.Add(Plain("⚠ scored from the title (no description) · (you) your own score"));
        ((TextBlock)tasks.Children[^1]).Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(tasks);
        return panel;
    }

    private UIElement TaskRow(MonthReport report, MemberReport m, ScoredItem item, int index)
    {
        var chip = ScoreChip(item.Score, 40, 34);
        chip.VerticalAlignment = VerticalAlignment.Center;
        // Click the score to change it.
        Pressable(chip, () => PickScore(chip, report, m.AccountId, index, item.Score));
        var titleText = new TextBlock { Text = item.Title + (item.Estimated ? "  ⚠" : "") + (item.Lead ? "  (you)" : ""), TextWrapping = TextWrapping.Wrap };
        // The title opens the small overview of the task(s); the keys open them in Crew.
        var title = new HyperlinkButton { Content = titleText, Padding = new Thickness(0), Foreground = Theme.B(Theme.Current.Text1), HorizontalAlignment = HorizontalAlignment.Left };
        title.Click += (_, _) => ShowOverview(title, item);
        var keys = Line("", item.Keys, "");
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { title, keys } };
        var row = new Grid { ColumnSpacing = 16, Padding = new Thickness(10, 10, 0, 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        row.Children.Add(chip);
        row.Children.Add(text);
        return new Border { BorderBrush = Brush("CrewDivider"), BorderThickness = new Thickness(0, 0, 0, 1), Child = row };
    }
}
