using Crew.App.Services;
using Crew.Core.Board;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Inbox: every Windows notification Crew showed (last 30 days), newest first, grouped by day. New ones since
/// the lead last looked are marked; a notification about an issue opens it in a Crew tab.
/// </summary>
public sealed class InboxPage
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly StackPanel _list = new() { Spacing = 8 };
    private long _seenBefore;

    public InboxPage()
    {
        var header = Text("Inbox", "TitleTextBlockStyle");
        var note = Text("The notifications Crew showed on Windows, newest first.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
        Root = new ScrollViewer
        {
            Content = new StackPanel { Spacing = 16, Padding = new Thickness(24, 16, 24, 24), Children = { new StackPanel { Spacing = 4, Children = { header, note } }, _list } },
        };
        _seenBefore = _host.State.InboxSeen();
        Toasts.Kept += () => App.RunOnUi(Render);
        Render();
    }

    public UIElement Root { get; }

    /// <summary>
    /// The first time (nothing kept yet): fills the Inbox from the stored activity, the same changes Crew notified
    /// about in the last 30 days, all marked seen so the bell doesn't light up for old news.
    /// </summary>
    public static void Backfill(AppHost host)
    {
        var state = host.State;
        if (state.Toasts(1).Count > 0) return;
        var since = DateTimeOffset.UtcNow.AddDays(-30);
        foreach (var e in state.RecentEvents(Crew.Core.State.StateStore.FeedLimit, since)
                     .Where(e => Crew.Core.Changes.ChangeDetector.ShouldToast(e, host.Settings)).OrderBy(e => e.At))
        {
            var (title, body) = Crew.Core.Changes.EventText.For(e);
            state.AddToast(title, body, e.IssueKey, e.At);
        }
        if (state.Toasts(1).FirstOrDefault() is { } newest) state.SetInboxSeen(newest.Id);
    }

    /// <summary>Marks everything shown as seen (the bell's badge clears); what was new stays marked until next time.</summary>
    public void MarkSeen()
    {
        var newest = _host.State.Toasts(1).FirstOrDefault()?.Id ?? 0;
        if (newest > _host.State.InboxSeen()) _host.State.SetInboxSeen(newest);
    }

    /// <summary>Called when the tab is shown again: what arrived since is marked new.</summary>
    public void Reopened()
    {
        _seenBefore = _host.State.InboxSeen();
        Render();
    }

    private void Render()
    {
        _list.Children.Clear();
        var items = _host.State.Toasts();
        if (items.Count == 0)
        {
            _list.Children.Add(Card(Text("No notifications yet. Changes to your team's issues show up here as Crew notifies you.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush")));
            return;
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var day in items.GroupBy(t => t.At.ToLocalTime().Date))
        {
            var label = day.Key == DateTime.Today ? "Today" : day.Key == DateTime.Today.AddDays(-1) ? "Yesterday" : day.Key.ToString("dddd d MMMM");
            var head = Text(label, "BodyStrongTextBlockStyle", "TextFillColorSecondaryBrush");
            head.Margin = new Thickness(2, _list.Children.Count == 0 ? 0 : 10, 0, 0);
            _list.Children.Add(head);
            foreach (var t in day) _list.Children.Add(Row(t, now));
        }
    }

    private UIElement Row(Crew.Core.State.StateStore.SentToast t, DateTimeOffset now)
    {
        var isNew = t.Id > _seenBefore;
        var dot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 7, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Background = isNew ? Brush("AccentFillColorDefaultBrush") : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        var title = new TextBlock { Text = t.Title, FontWeight = isNew ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap };
        var body = Text(t.Body, "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
        body.TextWrapping = TextWrapping.Wrap;
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        if (t.IssueKey is { } key)
        {
            var k = Text(key, "CaptionTextBlockStyle");
            k.Foreground = Brush("AccentTextFillColorPrimaryBrush");
            k.FontWeight = FontWeights.SemiBold;
            meta.Children.Add(k);
        }
        meta.Children.Add(Text(BoardView.Ago(t.At, now), "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
        var text = new StackPanel { Spacing = 3, Children = { title } };
        if (t.Body.Trim().Length > 0) text.Children.Add(body);
        text.Children.Add(meta);

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        grid.Children.Add(dot);
        grid.Children.Add(text);
        var card = Card(grid);
        card.Padding = new Thickness(14, 12, 16, 12);
        if (t.IssueKey is { } open) card.Tapped += (_, _) => App.OpenIssue(open); // in a Crew tab, not Jira
        return card;
    }
}
