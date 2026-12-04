using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The diff side panel: a row's click opens its PR's diff over the right of the table (the Diff tab's PR mode, made
/// compact), with Open in tab and close (or Esc, or a click anywhere outside it). Another row's click swaps the panel
/// to that PR.
/// </summary>
public sealed partial class PullRequestsPage
{
    private void SetUpPanel()
    {
        var p = Theme.Current;
        Grid.SetColumnSpan(_panel, 2);
        _panel.HorizontalAlignment = HorizontalAlignment.Right;
        _panel.Margin = new Thickness(0, -16, -24, -16); // over the page's padding, out to the tab's edges
        _panel.Background = Theme.B(p.Page);
        _panel.BorderBrush = Theme.B(p.Border);
        _panel.BorderThickness = new Thickness(1, 0, 0, 0);
        _panel.Transitions = [new PaneThemeTransition { Edge = EdgeTransitionLocation.Right }];
        var esc = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        esc.Invoked += (_, e) => { e.Handled = true; ClosePanel(); };
        _panel.KeyboardAccelerators.Add(esc);

        // A click outside the panel closes it, buttons included (handledEventsToo); a row's click switches it instead.
        _root.Background = Clear; // the page's empty space takes clicks too
        _root.AddHandler(UIElement.TappedEvent, new TappedEventHandler((_, e) =>
        {
            if (_panelPr is null) return;
            for (var d = e.OriginalSource as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
                if (d == _panel || d is Grid { Tag: PrDetails }) return;
            ClosePanel();
        }), handledEventsToo: true);
    }

    /// <summary>About 60% of the page, never under 640 px unless the page itself is narrower.</summary>
    private static double PanelWidth(double page) => Math.Max(320, Math.Min(page - 48, Math.Max(640, page * 0.6)));

    private static bool Same(PrDetails a, PrDetails b) => PullRequestBoard.SeenKey(a).Equals(PullRequestBoard.SeenKey(b), StringComparison.OrdinalIgnoreCase);

    private Brush RowBackground(PrDetails pr) => _panelPr is { } open && Same(open, pr) ? Theme.Soft(Theme.Current.Accent) : Clear;

    private void ShowPanel(PrDetails pr)
    {
        var open = _root.Children.Contains(_panel);
        if (open && _panelPr is { } shown && Same(shown, pr)) return;
        _panelPr = pr;
        _panel.Children.Clear();
        _panel.Children.Add(new DiffPage(pr, openInTab: () => OpenTab(pr), close: ClosePanel).Root);
        if (!open) _root.Children.Add(_panel);
        MarkSeen(pr);
        HighlightRows();
    }

    private void ClosePanel()
    {
        if (!_root.Children.Remove(_panel)) return;
        _panel.Children.Clear();
        _panelPr = null;
        HighlightRows();
    }

    /// <summary>The PR's diff in a Crew tab of its own (the panel closes).</summary>
    private void OpenTab(PrDetails pr)
    {
        MarkSeen(pr);
        ClosePanel();
        App.OpenPrDiff(pr);
    }

    /// <summary>Opened: its unread dot goes.</summary>
    private void MarkSeen(PrDetails pr)
    {
        if (!PullRequestBoard.IsUnread(pr, _host.Settings.PrSeen)) return;
        var key = PullRequestBoard.SeenKey(pr);
        MergeDialog.Remember(s => s.PrSeen[key] = pr.UpdatedAt);
        DrawRows();
    }

    /// <summary>The panel's PR is tinted in the list (rows on screen now; new ones take it as they're made).</summary>
    private void HighlightRows()
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(_rows); i++)
            if (VisualTreeHelper.GetChild(_rows, i) is Grid { Tag: PrDetails pr } g) g.Background = RowBackground(pr);
    }

    /// <summary>Whether a click landed on a button inside the row (title, merge), which does its own thing.</summary>
    private static bool OnButton(DependencyObject? hit, DependencyObject row)
    {
        for (var e = hit; e is not null && e != row; e = VisualTreeHelper.GetParent(e))
            if (e is ButtonBase) return true;
        return false;
    }

    private MenuFlyout RowMenu(PrDetails pr)
    {
        var diff = new MenuFlyoutItem { Text = "Open diff", Icon = new FontIcon { Glyph = "\uE8A0" } };
        var tab = new MenuFlyoutItem { Text = "Open in tab", Icon = new FontIcon { Glyph = "\uE8A7" } };
        var github = new MenuFlyoutItem { Text = "Open on GitHub", Icon = new FontIcon { Glyph = "\uE774" } };
        diff.Click += (_, _) => ShowPanel(pr);
        tab.Click += (_, _) => OpenTab(pr);
        github.Click += async (_, _) => { if (Uri.TryCreate(pr.Pr.Url, UriKind.Absolute, out var url)) await OpenLinkAsync(url); };
        var menu = new MenuFlyout { Items = { diff, tab, github } };
        if (PullRequests.IssueKeyOf(pr.Pr) is { } issue)
        {
            var jira = new MenuFlyoutItem { Text = $"Open {issue}", Icon = new FontIcon { Glyph = "\uE8A5" } };
            jira.Click += (_, _) => IssueDialog.Show(_root, issue);
            menu.Items.Add(jira);
        }
        return menu;
    }
}
