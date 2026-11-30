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
    private readonly Button _dismissAll = CrewButton("", "Dismiss all", text: true);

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
            Content = new StackPanel { Spacing = 16, Padding = new Thickness(24, 16, 24, 24), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Children = { header, _list } },
        };
        _host.NotificationsChanged += () => App.RunOnUi(Render);
        Render();
    }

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
            top.Children.Add(new FontIcon { Glyph = "", FontSize = 14, Foreground = Brush("SystemFillColorCriticalBrush"), VerticalAlignment = VerticalAlignment.Center });
            top.Children.Add(new TextBlock { Text = n.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            body.Children.Add(top);
            var detail = Text(n.Body, "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
            detail.IsTextSelectionEnabled = true;
            body.Children.Add(detail);
            body.Children.Add(Text(BoardView.Ago(n.At, now), "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            if (n.Model is { } model && _host.State.GetModelState(model) is { Disabled: true })
            {
                var enable = CrewButton("", "Re-enable", primary: true);
                var id = n.Id;
                enable.Click += (_, _) => { _host.ReEnableModel(model); _host.Dismiss(id); };
                buttons.Children.Add(enable);
            }
            var dismiss = CrewButton("", "Dismiss", text: true);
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
}
