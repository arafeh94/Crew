using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// One widget or file handler in the Marketplace: its icon, name, type and version, two lines of its description, and
/// its one next step (Install, Update or Open; an installed file handler, which has nothing to open, says Installed).
/// A featured one is taller, its icon on a band of its colour. Built once; <see cref="Refresh"/> changes it in place.
/// </summary>
internal sealed class MarketplaceCard
{
    private readonly Button _action = CrewButton("\uE896", "Install");
    private readonly StackPanel _done;
    private readonly TextBlock _meta;

    public GalleryItem Item { get; }
    public Border Root { get; }
    public bool Has { get; private set; }

    /// <summary>This Crew ships a newer copy than the installed one.</summary>
    public bool Newer { get; private set; }

    /// <param name="open">Shows its details (a click on the card, Enter or Space).</param>
    /// <param name="installed">Called with the widget's id ("" for a file handler) after an install or update.</param>
    public MarketplaceCard(GalleryItem item, Action open, Action<string> installed)
    {
        Item = item;
        var p = Theme.Current;
        var name = new TextBlock { Text = item.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
        _meta = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var description = new TextBlock
        {
            Text = item.Description,
            FontSize = 12.5,
            LineHeight = 18,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Theme.B(p.Text2),
        };
        _done = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = "\uE73E", FontSize = 11, Foreground = Theme.B(p.Text2) },
                new TextBlock { Text = "Installed", FontSize = 12.5, Foreground = Theme.B(p.Text2) },
            },
        };
        var actions = new Grid { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Children = { _action, _done } };

        Root = new Border
        {
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = item.Featured is not null ? Tall(name, description, actions) : Wide(name, description, actions),
            IsTabStop = true,
            UseSystemFocusVisuals = true,
        };
        AutomationProperties.SetName(Root, item.Name);
        Pressable(Root, open, _action);
        Root.KeyDown += (_, e) =>
        {
            // Only the card's own keys: Enter on its button is the button's.
            if (!ReferenceEquals(e.OriginalSource, Root) || e.Key is not (Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space)) return;
            e.Handled = true;
            open();
        };
        _action.Click += (_, _) =>
        {
            if (!Has || Newer) GalleryCards.Get(item, Root, select: false, installed);
            else if (WidgetHost.Instance.Store.Installed(item) is { } had) App.ShowWidget(had.Id);
        };
        Refresh();
        GalleryCards.FollowWork(Root, item, ShowAction);
    }

    /// <summary>A featured card: the icon on a band of its colour, the words, then the type and the action at the bottom.</summary>
    private Grid Tall(TextBlock name, TextBlock description, Grid actions)
    {
        name.FontSize = 15;
        var band = GalleryCards.IconTile(Item.Icon, WidgetColors.Of(Item.Slug, Item.Color), 78, radius: 0);
        band.Width = band.Height = double.NaN;
        band.CornerRadius = new CornerRadius(7, 7, 0, 0);
        band.VerticalAlignment = VerticalAlignment.Stretch;
        var words = new StackPanel { Spacing = 4, Margin = new Thickness(16, 14, 16, 12), Children = { name, description } };
        var foot = new Grid { ColumnSpacing = 8, Margin = new Thickness(16, 0, 14, 14), MinHeight = 32 };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(actions, 1);
        foot.Children.Add(_meta);
        foot.Children.Add(actions);
        var card = new Grid();
        card.RowDefinitions.Add(new RowDefinition { Height = new GridLength(84) });
        card.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(words, 1);
        Grid.SetRow(foot, 2);
        card.Children.Add(band);
        card.Children.Add(words);
        card.Children.Add(foot);
        return card;
    }

    /// <summary>Every other card: the icon, the words, the action, side by side.</summary>
    private Grid Wide(TextBlock name, TextBlock description, Grid actions)
    {
        var tile = GalleryCards.Tile(Item, 44);
        tile.VerticalAlignment = VerticalAlignment.Top;
        // The name keeps its width; the type and version take what's left.
        var line = new PullRequestsPage.ShrinkRow { Shrink = 1, Spacing = 8, Children = { name, _meta } };
        var words = new StackPanel { Spacing = 3, Children = { line, description } };
        var card = new Grid { ColumnSpacing = 14, Padding = new Thickness(14), MinHeight = 90 };
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(words, 1);
        Grid.SetColumn(actions, 2);
        card.Children.Add(tile);
        card.Children.Add(words);
        card.Children.Add(actions);
        return card;
    }

    /// <summary>Reads what's installed again (an update check reads files, so only after a change) and shows it.</summary>
    public void Refresh()
    {
        string? had = null;
        Has = GalleryCards.IsInstalled(Item);
        Newer = false;
        // A handler nobody changed takes the gallery's copy at start: there's never an update to offer.
        if (!GalleryCards.IsHandler(Item) && WidgetHost.Instance.Store.Installed(Item) is { } info)
        {
            Newer = WidgetHost.Instance.Store.UpdateAvailable(info, Item);
            if (Newer) had = WidgetHost.Instance.Store.InstalledVersion(info);
        }
        _meta.Text = GalleryCards.Meta(Item, had);
        var nothingToDo = Has && GalleryCards.IsHandler(Item);
        _done.Visibility = nothingToDo ? Visibility.Visible : Visibility.Collapsed;
        _action.Visibility = nothingToDo ? Visibility.Collapsed : Visibility.Visible;
        ShowAction();
    }

    /// <summary>The button: its next step, or how far an install under way is.</summary>
    private void ShowAction()
    {
        var (glyph, label) = !Has ? ("\uE896", "Install") : Newer ? ("\uE895", "Update") : ("\uE8A7", "Open");
        label = GalleryCards.WorkLabel(Item) ?? label;
        Relabel(_action, glyph, label);
        _action.IsEnabled = !GalleryCards.Busy(Item);
        AutomationProperties.SetName(_action, $"{label} {Item.Name}");
    }

    /// <summary>Its details are open beside the cards: the accent round it.</summary>
    public void Mark(bool on) => Root.BorderBrush = Theme.B(on ? Theme.Current.AccentText : Theme.Current.Border);

    public bool Shown
    {
        get => Root.Visibility == Visibility.Visible;
        set => Root.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }
}

/// <summary>
/// Cards in equal columns, as many as fit at <see cref="MinColumn"/> wide (at most <see cref="MaxColumns"/>); a row is
/// as high as its tallest card. Hidden cards leave no gap.
/// </summary>
internal sealed partial class CardGrid : Panel
{
    public double MinColumn { get; set; } = 400;
    public int MaxColumns { get; set; } = int.MaxValue;
    public double Spacing { get; set; } = 12;

    private (int Columns, double Width) Fit(double width)
    {
        var columns = (int)Math.Clamp(Math.Floor((width + Spacing) / (MinColumn + Spacing)), 1, MaxColumns);
        return (columns, Math.Max(0, (width - Spacing * (columns - 1)) / columns));
    }

    private List<UIElement[]> Rows(int columns) => Children.Where(c => c.Visibility == Visibility.Visible).Chunk(columns).ToList();

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? MinColumn : available.Width;
        var (columns, each) = Fit(width);
        double height = 0;
        foreach (var row in Rows(columns))
        {
            foreach (var c in row) c.Measure(new Size(each, double.PositiveInfinity));
            height += row.Max(c => c.DesiredSize.Height) + Spacing;
        }
        return new Size(width, Math.Max(0, height - Spacing));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (columns, each) = Fit(final.Width);
        double y = 0;
        foreach (var row in Rows(columns))
        {
            var height = row.Max(c => c.DesiredSize.Height);
            for (var i = 0; i < row.Length; i++) row[i].Arrange(new Rect(i * (each + Spacing), y, each, height));
            y += height + Spacing;
        }
        return final;
    }
}
