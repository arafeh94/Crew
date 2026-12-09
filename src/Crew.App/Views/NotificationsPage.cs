using Crew.App.Services;
using Crew.Core.Board;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>Model errors that need the lead: each with Dismiss (and Re-enable for stopped models), plus Dismiss all.</summary>
public sealed class NotificationsPage
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly Button _dismissAll = CrewButton("\uE74D", "Dismiss all", text: true);

    public NotificationsPage()
    {
        _dismissAll.Click += (_, _) => _host.DismissAll();
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Text("Notifications", "TitleTextBlockStyle"));
        Grid.SetColumn(_dismissAll, 1);
        header.Children.Add(_dismissAll);

        Root = new ScrollViewer
        {
            Content = new StackPanel { Spacing = 16, Padding = new Thickness(24, 16, 24, 24), HorizontalAlignment = HorizontalAlignment.Stretch, Children = { header, _list } },
        };
        // Subscribed only while on screen (a closed tab's page is let go). A change made while off screen is caught
        // on the way back by the shared change count.
        var root = (FrameworkElement)Root;
        void OnChanged() => App.RunOnUi(() => { if (root.IsLoaded) Render(); });
        int? seen = null;
        root.Loaded += (_, _) =>
        {
            _host.NotificationsChanged -= OnChanged;
            _host.NotificationsChanged += OnChanged;
            if (seen is { } s && s != Volatile.Read(ref s_changes)) Render();
            seen = null;
        };
        root.Unloaded += (_, _) => { _host.NotificationsChanged -= OnChanged; seen = Volatile.Read(ref s_changes); };
        Render();
    }

    /// <summary>How many times notifications changed since start: one app-wide subscription, so pages off screen can tell.</summary>
    private static int s_changes;
    static NotificationsPage() => AppHost.Instance.NotificationsChanged += () => Interlocked.Increment(ref s_changes);

    public UIElement Root { get; }

    private void Render()
    {
        _list.Children.Clear();
        var items = _host.Notifications();
        _dismissAll.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (items.Count == 0)
        {
            _list.Children.Add(Text("All clear. Model errors that need you show up here.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
            return;
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var n in items)
        {
            var body = new StackPanel { Spacing = 4 };
            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            top.Children.Add(new FontIcon { Glyph = "\uE7BA", FontSize = 14, Foreground = Brush("SystemFillColorCriticalBrush"), VerticalAlignment = VerticalAlignment.Center });
            top.Children.Add(new TextBlock { Text = n.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            body.Children.Add(top);
            // Collapsed: one readable line. Expanded: the full error as sent (often JSON), selectable.
            var summary = Text(Summary(n.Body), "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
            summary.MaxLines = 2;
            summary.TextTrimming = TextTrimming.CharacterEllipsis;
            body.Children.Add(summary);
            var full = new TextBlock
            {
                Text = n.Body.Trim(),
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Foreground = Brush("TextFillColorSecondaryBrush"),
            };
            var fullBox = new Border
            {
                Child = full,
                Visibility = Visibility.Collapsed,
                Background = Brush("CardBackgroundFillColorSecondaryBrush"),
                BorderBrush = Brush("CardStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 4, 0, 0),
            };
            var chevron = new FontIcon { Glyph = "\uE70D", FontSize = 11 };
            var toggleLabel = new TextBlock { Text = "Show details" };
            var toggle = new HyperlinkButton
            {
                Padding = new Thickness(0),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { toggleLabel, chevron } },
            };
            toggle.Click += (_, _) =>
            {
                var open = fullBox.Visibility == Visibility.Collapsed;
                fullBox.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                summary.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
                toggleLabel.Text = open ? "Hide details" : "Show details";
                chevron.Glyph = open ? "\uE70E" : "\uE70D";
            };
            body.Children.Add(fullBox);
            var foot = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            var ago = Text(BoardView.Ago(n.At, now), "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");
            ago.VerticalAlignment = VerticalAlignment.Center;
            foot.Children.Add(ago);
            foot.Children.Add(toggle);
            body.Children.Add(foot);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top };
            if (n.Model is { } model && _host.State.GetModelState(model) is { Disabled: true })
            {
                var enable = CrewButton("\uE72C", "Re-enable", primary: true);
                var id = n.Id;
                enable.Click += (_, _) => { _host.ReEnableModel(model); _host.Dismiss(id); };
                buttons.Children.Add(enable);
            }
            if (n.Model is { } paused)
            {
                // Where this model is set: the job in Settings → Models that uses it, or its place in Relay's order.
                var change = CrewButton("\uE8AB", "Switch model");
                change.Click += (_, _) => App.ShowSettings(SettingsPage.ModelSection + paused);
                buttons.Children.Add(change);
            }
            var dismiss = CrewButton("\uE711", "Dismiss", text: true);
            var nid = n.Id;
            dismiss.Click += (_, _) => _host.Dismiss(nid);
            buttons.Children.Add(dismiss);

            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(body);
            Grid.SetColumn(buttons, 1);
            row.Children.Add(buttons);
            _list.Children.Add(Card(row));
        }
    }

    /// <summary>
    /// One readable line: the explanation before "Reason:", plus the error's own "message" when the reason is JSON
    /// (e.g. "It hit a limit; Crew uses the next model meanwhile. Free usage limit reached…").
    /// </summary>
    private static string Summary(string body)
    {
        var text = body.Trim();
        var cut = text.IndexOf("Reason:", StringComparison.OrdinalIgnoreCase);
        var lead = (cut >= 0 ? text[..cut] : text).Trim();
        var m = System.Text.RegularExpressions.Regex.Match(text, "\"message\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
        string message;
        try { message = m.Success ? System.Text.RegularExpressions.Regex.Unescape(m.Groups[1].Value) : ""; }
        catch (ArgumentException) { message = m.Groups[1].Value; }
        if (message.Length == 0 && cut >= 0) message = text[(cut + "Reason:".Length)..].Trim();
        var line = (lead + " " + message).Trim();
        return System.Text.RegularExpressions.Regex.Replace(line, @"\s+", " ");
    }
}
