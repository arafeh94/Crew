using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>The Pull Requests table's row: unread dot, title cell, Into, reviewers, diff size and the merge icon.</summary>
public sealed partial class PullRequestsPage
{
    private static readonly SolidColorBrush Clear = new(Microsoft.UI.Colors.Transparent);

    /// <summary>Everything a row shows: two equal faces look the same, so the row built for one serves the other.</summary>
    private sealed record RowFace(PrDetails Pr, string Ago, bool Unread, bool Wide, object Theme)
    {
        public bool Same(RowFace o) => Ago == o.Ago && Unread == o.Unread && Wide == o.Wide && ReferenceEquals(Theme, o.Theme)
            && PullRequestBoard.SameContent(Pr, o.Pr);
    }

    private RowFace FaceOf(PrDetails pr) => new(pr, BoardView.Ago(pr.UpdatedAt, DateTimeOffset.Now),
        PullRequestBoard.IsUnread(pr, _host.Settings.PrSeen), _wide, Theme.Current);

    /// <summary>Each pull request's row, built the first time it's on screen and kept: every view that lists it shows the same one.</summary>
    private readonly Dictionary<string, (RowFace Face, Grid Row)> _keptRows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Rows kept off screen at most (the list's own plus the other views').</summary>
    private const int KeepRows = 300;

    /// <summary>The list on the table now, in order.</summary>
    private System.Collections.ObjectModel.ObservableCollection<RowFace> _faces = [];

    /// <summary>Rows built since the last view pick (its "timing:" line).</summary>
    private int _rowsBuilt;

    /// <summary>
    /// Puts the list on the table. The same pull requests in the same order (a fetch that found nothing new, which is
    /// most of them): only the rows that changed are replaced, so nothing at all when none did. Every answer rebuilt
    /// every row before: a view pick drew its list up to four times.
    /// </summary>
    private void ShowRows(List<RowFace> list)
    {
        if (list.Count == _faces.Count && list.Zip(_faces).All(x => Same(x.First.Pr, x.Second.Pr)))
        {
            for (var i = 0; i < list.Count; i++)
                if (!list[i].Same(_faces[i])) _faces[i] = list[i];
            return;
        }
        _faces = new(list);
        _rows.ItemsSource = _faces;
        if (_keptRows.Count <= KeepRows) return;
        var listed = list.Select(f => PullRequestBoard.SeenKey(f.Pr)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in _keptRows.Keys.Where(k => !listed.Contains(k)).ToList()) _keptRows.Remove(key);
    }

    private UIElement KeptRow(RowFace face)
    {
        var key = PullRequestBoard.SeenKey(face.Pr);
        if (_keptRows.TryGetValue(key, out var kept) && kept.Face.Same(face))
        {
            kept.Row.Background = RowBackground(face.Pr); // the panel may have opened or closed on it meanwhile
            return kept.Row;
        }
        _rowsBuilt++;
        var row = Row(face);
        _keptRows[key] = (face, row);
        return row;
    }

    /// <summary>The table's columns, the same for the header, the rows and the skeleton. The Diff column goes on a narrow page.</summary>
    private Grid RowGrid() => new()
    {
        ColumnSpacing = 12,
        ColumnDefinitions =
        {
            new ColumnDefinition { Width = new GridLength(8) },
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            new ColumnDefinition { Width = new GridLength(130) },
            new ColumnDefinition { Width = new GridLength(_wide ? 190 : 170) },
            new ColumnDefinition { Width = new GridLength(_wide ? 84 : 0) },
            new ColumnDefinition { Width = new GridLength(240) }, // the merge button (its label is capped to fit)
        },
    };

    private static void Place(Grid g, FrameworkElement e, int column)
    {
        Grid.SetColumn(e, column);
        g.Children.Add(e);
    }

    private Grid Row(RowFace face)
    {
        var pr = face.Pr;
        var p = Theme.Current;
        var g = RowGrid();
        g.Padding = new Thickness(14, 11, 14, 11);
        g.BorderThickness = new Thickness(0, 0, 0, 1);
        g.BorderBrush = Brush("CrewDivider");
        g.Tag = pr;
        g.Background = RowBackground(pr);
        Hover(g, () => g.Background = Theme.B(p.Card2), () => g.Background = RowBackground(pr)); // moving between its buttons isn't leaving
        // A click anywhere but on a button opens the diff beside the list; right-click (or the menu key) has the rest.
        g.Tapped += (_, e) => { if (!OnButton(e.OriginalSource as DependencyObject, g)) ShowPanel(pr); };
        // A middle click opens the PR's diff in a tab of its own, as a browser opens a link in a new tab.
        g.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (!e.GetCurrentPoint(g).Properties.IsMiddleButtonPressed) return;
            e.Handled = true;
            OpenTab(pr);
        }), handledEventsToo: true); // on the title and other buttons too
        // The menu is made when it's asked for: a list of 80 made 80 menus nobody opened.
        g.ContextRequested += (_, e) =>
        {
            e.Handled = true;
            var menu = RowMenu(pr);
            if (e.TryGetPosition(g, out var at)) menu.ShowAt(g, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = at });
            else menu.ShowAt(g);
        };

        if (face.Unread)
        {
            var dot = new Ellipse { Width = 8, Height = 8, Fill = Theme.B(p.Info), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(dot, "Updated since you last viewed");
            Place(g, dot, 0);
        }
        Place(g, TitleCell(pr, face.Ago), 1);
        var into = MergeDialog.BranchPill(pr.Pr.Base);
        into.MaxWidth = 130;
        into.HorizontalAlignment = HorizontalAlignment.Center;
        Place(g, into, 2);
        Place(g, ReviewerCell(pr), 3);
        if (_wide) Place(g, DiffCell(pr), 4);
        Place(g, MergeCell(pr), 5);
        return g;
    }

    /// <summary>
    /// Line 1: repo chip, title, draft and label pills. Line 2: #n · by author · ⎇ head · updated · comments. The title
    /// opens the Jira issue it names (in its title or branch) in a dialog, else the diff panel.
    /// </summary>
    private FrameworkElement TitleCell(PrDetails pr, string ago)
    {
        var p = Theme.Current;
        var n = pr.Pr.Number;
        var title = new TextBlock
        {
            Text = pr.Pr.Title,
            FontSize = 14.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        var link = new Button
        {
            Content = title,
            Padding = new Thickness(0),
            MinHeight = 0,
            MinWidth = 0,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        Paint(link, Clear, Clear, Clear, Theme.B(pr.Pr.Draft ? p.Text2 : p.Text1), Theme.B(p.AccentText), Clear, Clear);
        link.PointerEntered += (_, _) => title.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
        link.PointerExited += (_, _) => title.TextDecorations = Windows.UI.Text.TextDecorations.None;
        var issue = PullRequests.IssueKeyOf(pr.Pr);
        AutomationProperties.SetName(link, issue is null ? $"#{n} {pr.Pr.Title}" : $"#{n} {pr.Pr.Title}, opens {issue}");
        link.Click += (_, _) =>
        {
            if (issue is null) ShowPanel(pr);
            else IssueDialog.Show(link, issue);
        };

        var labels = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (pr.Pr.Draft) labels.Children.Add(MergeDialog.Pill("Draft", Theme.B(p.Card2), Theme.B(p.Text2)));
        // Every label on a wide page; on a narrow one the first and "+N" (the title gives way, ending in "…").
        foreach (var l in _wide ? pr.Labels : pr.Labels.Take(1)) labels.Children.Add(MergeDialog.Pill(l, Theme.B(p.Card2), Theme.B(p.Text2), caps: false));
        if (!_wide && pr.Labels.Count > 1) labels.Children.Add(MergeDialog.Pill($"+{pr.Labels.Count - 1}", Theme.B(p.Card2), Theme.B(p.Text2), caps: false));
        AutomationProperties.SetName(labels, pr.Labels.Count == 0 ? "" : "Labels: " + string.Join(", ", pr.Labels));
        labels.Visibility = labels.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var line1 = new ShrinkRow { Shrink = 1, Spacing = 8, Children = { MergeDialog.RepoChip(RepoName(pr.Repo)), link, labels } };

        var comments = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Children =
            {
                new FontIcon { Glyph = "\uE90A", FontSize = 12, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center },
                Meta(pr.Comments.ToString(System.Globalization.CultureInfo.CurrentCulture)),
            },
        };
        AutomationProperties.SetName(comments, pr.Comments == 1 ? "1 comment" : $"{pr.Comments} comments");
        var line2 = new ShrinkRow
        {
            Shrink = 4,
            Children =
            {
                Meta($"#{n}", mono: true), Meta("·"), Meta("by " + pr.Pr.Author), Meta("·"),
                Meta("⎇ " + pr.Pr.Head, mono: true), Meta("·"),
                Meta(ago), Meta("·"), comments,
            },
        };
        return new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { line1, line2 } };
    }

    private static TextBlock Meta(string text, bool mono = false)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = mono ? 12 : 12.5,
            Foreground = Theme.B(Theme.Current.Text2),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (mono) t.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        return t;
    }

    /// <summary>Up to 3 reviewers (avatar, then name over their state pill), then "+N".</summary>
    private static FrameworkElement ReviewerCell(PrDetails pr)
    {
        var p = Theme.Current;
        if (pr.Reviewers.Count == 0) return Meta(pr.Pr.Draft ? "Draft · no reviewers" : "No reviewer");
        var stack = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var r in pr.Reviewers.Take(3))
        {
            var name = new TextBlock { Text = r.Login, FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
            var entry = new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            };
            var avatar = Avatar(r.Login, 24);
            avatar.VerticalAlignment = VerticalAlignment.Center;
            entry.Children.Add(avatar);
            var lines = new StackPanel { Spacing = 3, Children = { name, MergeDialog.ReviewPill(r.State) } };
            Grid.SetColumn(lines, 1);
            entry.Children.Add(lines);
            stack.Children.Add(entry);
        }
        if (pr.Reviewers.Count > 3) stack.Children.Add(Meta($"+{pr.Reviewers.Count - 3}"));
        return stack;
    }

    private static FrameworkElement DiffCell(PrDetails pr)
    {
        var p = Theme.Current;
        var adds = Meta("+" + pr.Additions, mono: true);
        adds.Foreground = Theme.B(Theme.TextOn(p.Success));
        var dels = Meta("−" + pr.Deletions, mono: true);
        dels.Foreground = Theme.B(Theme.TextOn(p.Critical));
        var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Children = { adds, dels } };
        AutomationProperties.SetName(cell, $"{pr.Additions} lines added, {pr.Deletions} removed");
        return cell;
    }

    /// <summary>The shared merge button, greyed when GitHub won't merge it now (a click then says why).</summary>
    private FrameworkElement MergeCell(PrDetails pr)
    {
        if (!pr.State.Equals("OPEN", StringComparison.OrdinalIgnoreCase)) return new Border();
        var merge = new MergeButton(() => [pr.Repo], () => Task.FromResult<IReadOnlyList<PrDetails>>([pr]), merged => { foreach (var m in merged) Merged(m); },
            closed: closed => { foreach (var c in closed) Merged(c); }) // closed: it leaves the list the same way
        {
            Blocker = pr.MergeBlocker,
        };
        merge.Root.HorizontalAlignment = HorizontalAlignment.Right;
        return merge.Root;
    }


    /// <summary>A merge from the row's dialog: the row leaves the list and the views are counted again.</summary>
    private void Merged(PrDetails pr)
    {
        _changedAt = DateTimeOffset.Now; // the other views' lists are from before it
        _prs = _prs.Where(x => !(x.Repo.Equals(pr.Repo, StringComparison.OrdinalIgnoreCase) && x.Pr.Number == pr.Pr.Number)).ToList();
        if (_viewName is not null && _counts.TryGetValue(_viewName, out var c) && c > 0) _counts[_viewName] = c - 1;
        DrawRows();
        var scope = Scope();
        var (list, at, key) = (_prs, _fetchedAt ?? DateTimeOffset.Now, PrListCache.Key(scope, _filter));
        _ = Task.Run(() => Cache.Put(key, list, at));
        _ = CountViewsAsync(scope, _filter);
    }
}
