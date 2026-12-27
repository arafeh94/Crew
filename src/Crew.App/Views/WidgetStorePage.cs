using Crew.App.Services;
using Crew.Core.Handlers;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Marketplace (the gallery's Open Marketplace, the launcher's Marketplace), in a tab: a search box, filter tabs
/// (All, Installed, Updates while there are any, then each type) and Create Widget on top; under them every ready-made
/// widget and file handler as cards, the featured ones first, then Widgets, Viewers (Markdown, PDF, Word …) and
/// Languages (GDScript, TOML …). A click on a card opens its details in a panel beside the cards; ×, Esc or the card
/// again closes it. The cards (<see cref="MarketplaceCard"/>) are built once each; a search or filter only shows and
/// hides them. An install here doesn't leave the Marketplace: a toast offers Open.
/// </summary>
internal sealed class WidgetStorePage
{
    /// <summary>A heading with how many of its cards are shown, and the cards.</summary>
    private sealed record Section(FrameworkElement Head, TextBlock? Count, CardGrid Grid, List<MarketplaceCard> Cards);

    private const double PanelWidth = 444;
    /// <summary>Narrower than this, the details cover the cards instead of standing beside them.</summary>
    private const double Beside = 900;

    private readonly Dictionary<string, MarketplaceCard> _cards = [];
    private readonly List<Section> _sections = [];
    private readonly List<(string Key, string Label)> _filters = [("all", "All"), ("installed", "Installed"), ("updates", "Updates")];
    private readonly Segments _tabs;
    private readonly TextBox _search = new() { PlaceholderText = "Search Marketplace" };
    /// <summary>The file handlers, by their item's slug (a search finds them by the files they open too).</summary>
    private readonly Dictionary<string, FileHandler> _handlers = [];
    private readonly TextBlock _none;
    private readonly Grid _body = new();
    private readonly Border _panel;
    private readonly Grid _details = new();
    private readonly ScrollViewer _detailsScroll;
    private string _filter = "all";
    private string? _selected;

    public UIElement Root { get; }

    public WidgetStorePage()
    {
        var p = Theme.Current;
        var started = System.Diagnostics.Stopwatch.StartNew();
        var handlers = FileHandlerHost.Gallery();
        foreach (var h in handlers) _handlers[GalleryCards.HandlerPrefix + h.Slug] = h;
        List<GalleryItem> items = [.. Gallery.List(Path.Combine(AppContext.BaseDirectory, "WidgetGallery")), .. handlers.Select(GalleryCards.ItemOf)];
        foreach (var type in items.Select(i => i.Type).OfType<string>().Distinct().OrderBy(t => t, StringComparer.Ordinal))
            _filters.Add((type, Plural(type)));
        _none = new TextBlock { Text = "Nothing matches", FontSize = 13, Foreground = Theme.B(p.Text2), Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed };

        var list = new StackPanel { Padding = new Thickness(32, 0, 24, 24) };
        Add(list, "Featured", items.Where(i => i.Featured is not null).OrderBy(i => i.Featured), featured: true);
        var rest = items.Where(i => i.Featured is null).ToList();
        Add(list, "Widgets", rest.Where(i => !GalleryCards.IsHandler(i)));
        Add(list, "Viewers", rest.Where(i => i.Type == HandlerKinds.Viewer));
        Add(list, "Languages", rest.Where(i => GalleryCards.IsHandler(i) && i.Type != HandlerKinds.Viewer));
        list.Children.Add(_none);

        _tabs = new Segments(_filters.Select(f => ("", f.Label)).ToList(), new Thickness(0));
        _tabs.Picked += i => { _filter = _filters[i].Key; Apply(); };
        _search.TextChanged += (_, _) => Apply();
        var create = CrewButton("\uE710", "Create Widget", primary: true);
        create.Click += (_, _) => App.CreateWidget();

        // The search and the tabs share what Create Widget leaves, each up to its own width.
        var find = new Grid { ColumnSpacing = 16 };
        find.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 160, MaxWidth = 340 });
        find.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MaxWidth = 760 });
        var search = SearchField(_search);
        search.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_tabs.Root, 1);
        find.Children.Add(search);
        find.Children.Add(_tabs.Root);
        var bar = new Grid { ColumnSpacing = 16, Padding = new Thickness(32, 20, 32, 12) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(create, 1);
        bar.Children.Add(find);
        bar.Children.Add(create);

        _detailsScroll = new ScrollViewer { Content = _details, Padding = new Thickness(24, 28, 24, 24) };
        var close = ToolButton("\uE711", "Close");
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(0, 10, 10, 0);
        close.Click += (_, _) => Select(null);
        _panel = new Border
        {
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 4, 32, 24),
            Visibility = Visibility.Collapsed,
            Child = new Grid { Children = { _detailsScroll, close } },
        };
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _body.Children.Add(new ScrollViewer { Content = list });
        _body.Children.Add(_panel);
        _body.SizeChanged += (_, e) => { if (e.NewSize.Width != e.PreviousSize.Width) PlacePanel(); };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_body, 1);
        root.Children.Add(bar);
        root.Children.Add(_body);
        root.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape || _selected is null) return;
            e.Handled = true;
            Select(null);
        };
        Root = root;

        // An install, update or removal (here or in the gallery): its card, the filter and the details follow.
        GalleryCards.Follow(root, slug =>
        {
            if (slug.Length == 0) foreach (var c in _cards.Values) c.Refresh();
            else if (_cards.TryGetValue(slug, out var card)) card.Refresh();
            ShowUpdates();
            Apply();
            if (slug.Length == 0 || slug == _selected) ShowDetails();
        });
        ShowUpdates();
        Apply();
        Log.Write($"timing: widget store drawn in {started.ElapsedMilliseconds} ms ({_cards.Count} items)");
    }

    /// <summary>A heading and its cards (each built once).</summary>
    private void Add(StackPanel list, string title, IEnumerable<GalleryItem> items, bool featured = false)
    {
        var p = Theme.Current;
        var count = featured ? null : new TextBlock { FontSize = 13, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, featured ? 4 : 28, 0, 12) };
        head.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) });
        if (count is not null) head.Children.Add(count);
        var grid = featured ? new CardGrid { MinColumn = 250, MaxColumns = 5, Spacing = 16 } : new CardGrid();
        var cards = new List<MarketplaceCard>();
        foreach (var item in items)
        {
            var card = new MarketplaceCard(item, () => Select(_selected == item.Slug ? null : item.Slug), id => Installed(item, id));
            _cards[item.Slug] = card;
            cards.Add(card);
            grid.Children.Add(card.Root);
        }
        list.Children.Add(head);
        list.Children.Add(grid);
        _sections.Add(new Section(head, count, grid, cards));
    }

    /// <summary>The Updates tab: how many are waiting, and hidden while there are none.</summary>
    private void ShowUpdates()
    {
        var at = _filters.FindIndex(f => f.Key == "updates");
        var n = _cards.Values.Count(c => c.Newer);
        if (n > 0) _tabs.SetLabel(at, $"Updates ({n})");
        _tabs.SetShown(at, n > 0);
        if (n > 0 || _filter != "updates") return;
        _filter = "all";
        _tabs.Select(0);
    }

    /// <summary>A heading in the details.</summary>
    private static TextBlock Head(string text) => new()
    {
        Text = text,
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        Foreground = Theme.B(Theme.Current.Text1),
        Margin = new Thickness(0, 14, 0, 0),
    };

    private static string Plural(string type) => type switch
    {
        "game" => "Games",
        "utility" => "Utilities",
        "report" => "Reports",
        "chat" => "Chat",
        HandlerKinds.Viewer => "Viewers",
        HandlerKinds.Language => "Languages",
        _ => char.ToUpperInvariant(type[0]) + type[1..],
    };

    /// <summary>Installed or updated from the store: it stays in front; a toast opens the widget.</summary>
    private void Installed(GalleryItem item, string id)
    {
        if (id.Length == 0) Toast(_search, $"{item.Name} installed"); // a file handler: Files uses it now
        else Toast(_search, $"{item.Name} installed", action: ("Open", () => App.ShowWidget(id)));
    }

    /// <summary>Opens an item's details beside the cards, or closes them (null).</summary>
    private void Select(string? slug)
    {
        // The mark moves: only the card that had it and the one that gets it change.
        var was = _selected is not null && _cards.TryGetValue(_selected, out var old) ? old : null;
        was?.Mark(false);
        _selected = slug;
        var now = slug is not null && _cards.TryGetValue(slug, out var card) ? card : null;
        now?.Mark(true);
        ShowDetails();
        _detailsScroll.ChangeView(null, 0, null, disableAnimation: true);
        PlacePanel();
        // The columns change with the panel, so the card moves: keep it in sight. Closed: the keyboard goes back to it.
        if ((now ?? was) is not { Shown: true } at) return;
        _body.DispatcherQueue.TryEnqueue(() =>
        {
            at.Root.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            if (now is null) at.Root.Focus(FocusState.Programmatic);
        });
    }

    /// <summary>The details beside the cards, or over them in a narrow tab.</summary>
    private void PlacePanel()
    {
        _panel.Visibility = _selected is null ? Visibility.Collapsed : Visibility.Visible;
        var over = _body.ActualWidth > 0 && _body.ActualWidth < Beside;
        Grid.SetColumn(_panel, over ? 0 : 1);
        Grid.SetColumnSpan(_panel, over ? 2 : 1);
        _panel.Width = over ? double.NaN : PanelWidth;
        _panel.Margin = new Thickness(over ? 32 : 0, 4, 32, 24);
    }

    /// <summary>The search and the filter tab: shows the cards that match (kept, never rebuilt), and each heading's count.</summary>
    private void Apply()
    {
        var words = _search.Text.Trim();
        bool Matches(MarketplaceCard c) =>
            _filter switch { "all" => true, "installed" => c.Has, "updates" => c.Newer, _ => c.Item.Type == _filter }
            && (words.Length == 0
                || c.Item.Name.Contains(words, StringComparison.CurrentCultureIgnoreCase)
                || c.Item.Description.Contains(words, StringComparison.CurrentCultureIgnoreCase)
                || (c.Item.Type ?? "").Contains(words, StringComparison.OrdinalIgnoreCase)
                || (_handlers.TryGetValue(c.Item.Slug, out var h) && Opens(h).Any(n => n.Contains(words.TrimStart('.'), StringComparison.OrdinalIgnoreCase))));
        var any = false;
        foreach (var section in _sections)
        {
            var n = 0;
            foreach (var card in section.Cards)
            {
                var shown = Matches(card);
                if (card.Shown != shown) card.Shown = shown;
                if (shown) n++;
            }
            section.Head.Visibility = section.Grid.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (section.Count is not null) section.Count.Text = n.ToString();
            section.Grid.InvalidateMeasure();
            any |= n > 0;
        }
        _none.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// The picked item's details (drawn again when it or its install changes): its icon, name, type and version, its
    /// actions, its whole description, then what a widget uses, or the files a file handler opens and where.
    /// </summary>
    private void ShowDetails()
    {
        _details.Children.Clear();
        if (_selected is null || !_cards.TryGetValue(_selected, out var card)) return;
        var item = card.Item;
        var p = Theme.Current;
        var store = WidgetHost.Instance.Store;
        var handler = _handlers.GetValueOrDefault(item.Slug);
        var widget = handler is null ? store.Installed(item) : null;

        var name = new TextBlock { Text = item.Name, FontSize = 24, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text1) };
        var meta = new TextBlock { Text = GalleryCards.Meta(item, null) + " · Ships with Crew", FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text2) };
        var words = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0), Children = { name, meta } };
        var top = new Grid { ColumnSpacing = 18 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(words, 1);
        top.Children.Add(GalleryCards.Tile(item, 72));
        top.Children.Add(words);

        var buttons = new PullRequestsPage.WrapRow { Spacing = 8, LineSpacing = 8, Margin = new Thickness(0, 14, 0, 0) };
        void Button(string glyph, string label, Action<Button> run, bool primary = false)
        {
            var b = CrewButton(glyph, label, primary);
            b.Click += (_, _) => run(b);
            buttons.Children.Add(b);
        }
        // Install, Update or Reinstall: how far it is while it's under way. (_search: these details are drawn again after it.)
        void Get(string glyph, string label, bool primary)
        {
            var b = CrewButton(glyph, label, primary);
            void Show()
            {
                Relabel(b, glyph, GalleryCards.WorkLabel(item) ?? label);
                b.IsEnabled = !GalleryCards.Busy(item);
            }
            Show();
            GalleryCards.FollowWork(b, item, Show);
            b.Click += (_, _) => GalleryCards.Get(item, _search, select: false, id => Installed(item, id));
            buttons.Children.Add(b);
        }
        if (!card.Has) Get("\uE896", "Install", primary: true);
        else
        {
            if (card.Newer) Get("\uE895", "Update", primary: true);
            if (widget is not null) Button("\uE8A7", "Open", _ => App.ShowWidget(widget.Id));
            if (!card.Newer) Get("\uE72C", "Reinstall", primary: false);
            Button("\uE74D", "Remove", async b => await GalleryCards.RemoveAsync(item, b));
        }

        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(top);
        body.Children.Add(buttons);
        body.Children.Add(new Border { Height = 1, Background = Theme.B(p.Border), Margin = new Thickness(0, 14, 0, 0) });
        body.Children.Add(Head("Details"));
        body.Children.Add(new TextBlock { Text = item.Description, FontSize = 14, LineHeight = 22, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text1) });
        if (handler is not null) AddHandler(body, handler);
        else
        {
            body.Children.Add(Head("Uses"));
            var uses = Gallery.Uses(item.Dir);
            if (uses.Count == 0) body.Children.Add(UseLine("\uE72E", "Nothing outside the widget"));
            foreach (var use in uses)
            {
                var (glyph, text) = UseOf(use);
                body.Children.Add(UseLine(glyph, text));
            }
        }
        if (card.Newer && widget is not null && store.InstalledVersion(widget) is { } had && had != item.Version)
        {
            body.Children.Add(Head("Version"));
            body.Children.Add(new TextBlock { Text = $"{had} installed, {item.Version} available", FontSize = 13.5, Foreground = Theme.B(p.Text2) });
        }
        _details.Children.Add(body);
    }

    /// <summary>The names a handler opens: its extensions, whole file names, and names that start so ("Dockerfile*").</summary>
    private static IEnumerable<string> Opens(FileHandler h) => h.Extensions.Concat(h.Filenames).Concat(h.Prefixes.Select(x => x + "*"));

    /// <summary>A file handler's own details: the files it opens, and where.</summary>
    private static void AddHandler(StackPanel body, FileHandler h)
    {
        var p = Theme.Current;
        body.Children.Add(Head("Opens"));
        var files = new PullRequestsPage.WrapRow { Spacing = 6, LineSpacing = 6 };
        foreach (var n in Opens(h)) files.Children.Add(MergeDialog.Pill(n, Theme.B(p.Card2), Theme.B(p.Text2), caps: false));
        body.Children.Add(files);
        body.Children.Add(Head("Where"));
        body.Children.Add(UseLine(h.IsViewer ? "\uE8A1" : "\uE943",
            h.IsViewer ? h.Editor is null ? "Shows these files in the Git tab's Files, with Code beside Preview for text"
                    : "Shows these files in the Git tab's Files, with Code and its Editor beside Preview"
                : "Colours these files in Files, diffs and pull requests"));
        if (h.Skill is not null) body.Children.Add(UseLine("\uE99A", "Tells Ask Claude how to read and make these files"));
    }

    private static (string Glyph, string Text) UseOf(string use) => use switch
    {
        "jira" => ("\uE9D5", "Jira, as you: reads your issues and can change them"),
        "bugs" => ("\uEBE8", "Fills in a bug report; nothing is created until you press Create"),
        "ai" => ("\uE99A", "AI models through Relay"),
        "teams" => ("\uE823", "Microsoft Teams: your time clock"),
        "files" => ("\uE8B7", "Folders on this PC that you pick"),
        "notify" => ("\uEA8F", "Windows notifications"),
        _ => ("\uE946", use),
    };

    private static Grid UseLine(string glyph, string text)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Theme.B(Theme.Current.Text2), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        var words = new TextBlock { Text = text, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(Theme.Current.Text2) };
        Grid.SetColumn(words, 1);
        return new Grid
        {
            ColumnSpacing = 10,
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { icon, words },
        };
    }
}
