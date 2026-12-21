using Crew.App.Services;
using Crew.Core.Handlers;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The widget store (the gallery's "Show all", the launcher's Store), in a tab, like an editor's extensions view: on the
/// left a search box, filter tabs (All, Installed, then each type) and every ready-made widget, featured ones first;
/// on the right the one picked: its tile, name, tags and version, Install or Open · Update · Reinstall · Remove, its
/// description and what it uses. The rows are the gallery's own (<see cref="GalleryCards.Row"/>), built once each; a
/// search or filter only shows and hides them. An install here doesn't leave the store: a toast offers Open. File
/// handlers are here too (Viewers: Markdown, PDF, Word …; Languages: GDScript, TOML …), in the same rows: installed,
/// the Git tab's Files opens those files with them.
/// </summary>
internal sealed class WidgetStorePage
{
    private readonly IReadOnlyList<GalleryItem> _items;
    private readonly Dictionary<string, (Grid Cell, Border Back, Border Mark)> _cells = [];
    private readonly List<(string Key, string Label)> _filters = [("all", "All"), ("installed", "Installed")];
    private readonly TextBox _search = new() { PlaceholderText = "Search Marketplace", Padding = new Thickness(0, 6, 8, 6) };
    private readonly TextBlock _featuredHead = Head("Featured");
    private readonly TextBlock _allHead = Head("All");
    /// <summary>The file handlers in the list, by their item's slug (a search finds them by the files they open too).</summary>
    private readonly Dictionary<string, FileHandler> _handlers = [];
    private readonly TextBlock _none;
    private readonly Grid _details = new() { MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
    private string _filter = "all";
    private string? _selected;

    private static readonly SavedWidth ListWidth = new("marketplace-list-width.txt");

    public UIElement Root { get; }

    public WidgetStorePage()
    {
        var p = Theme.Current;
        var started = System.Diagnostics.Stopwatch.StartNew();
        var handlers = FileHandlerHost.Gallery();
        foreach (var h in handlers) _handlers[GalleryCards.HandlerPrefix + h.Slug] = h;
        _items = [.. Gallery.List(Path.Combine(AppContext.BaseDirectory, "WidgetGallery")), .. handlers.Select(GalleryCards.ItemOf)];
        foreach (var type in _items.Select(i => i.Type).OfType<string>().Distinct().OrderBy(t => t, StringComparer.Ordinal))
            _filters.Add((type, Plural(type)));
        _none = new TextBlock { Text = "Nothing matches", FontSize = 13, Foreground = Theme.B(p.Text3), Margin = new Thickness(12, 8, 0, 0), Visibility = Visibility.Collapsed };

        var tabs = new Segments(_filters.Select(f => ("", f.Label)).ToList(), new Thickness(0));
        tabs.Picked += i => { _filter = _filters[i].Key; Apply(); };
        _search.TextChanged += (_, _) => Apply();

        var featured = _items.Where(i => i.Featured is not null).OrderBy(i => i.Featured).ToList();
        var rest = _items.Where(i => i.Featured is null).ToList();
        var list = new StackPanel { Spacing = 2 };
        list.Children.Add(_featuredHead);
        foreach (var item in featured) list.Children.Add(Cell(item));
        list.Children.Add(_allHead);
        foreach (var item in rest) list.Children.Add(Cell(item));
        list.Children.Add(_none);
        _featuredHead.Margin = new Thickness(12, 4, 0, 6);
        if (featured.Count == 0) _featuredHead.Visibility = Visibility.Collapsed;

        var left = new Grid { RowSpacing = 12, Padding = new Thickness(24, 20, 16, 0) };
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var scroll = new ScrollViewer { Content = list, Padding = new Thickness(0, 0, 8, 16) };
        Grid.SetRow(tabs.Root, 1);
        Grid.SetRow(scroll, 2);
        left.Children.Add(SearchField(_search));
        left.Children.Add(tabs.Root);
        left.Children.Add(scroll);

        var line = new Border { Width = 1, Background = Theme.B(p.Border), Margin = new Thickness(0, 16, 0, 16) };
        var right = new ScrollViewer { Content = _details, Padding = new Thickness(32, 28, 32, 24) };
        var root = new Grid();
        // The widgets' column: drag its right edge to resize it (ResizeGrip.LeftColumn, as every list beside its content).
        var listColumn = new ColumnDefinition { Width = ResizeGrip.ColumnWidth(ListWidth, 560, 380, 800) };
        root.ColumnDefinitions.Add(listColumn);
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(line, 1);
        Grid.SetColumn(right, 2);
        root.Children.Add(left);
        root.Children.Add(line);
        root.Children.Add(right);
        ResizeGrip.LeftColumn(root, () => listColumn, ListWidth, 380, 800, 420, "Resize the widget list");
        Root = root;

        // An install, update or removal (here or in the gallery): the filter and the details follow.
        GalleryCards.Follow(root, slug =>
        {
            if (_filter == "installed") Apply();
            if (slug.Length == 0 || slug == _selected) ShowDetails();
        });
        Select((featured.FirstOrDefault() ?? _items.FirstOrDefault())?.Slug);
        Log.Write($"timing: widget store drawn in {started.ElapsedMilliseconds} ms ({_items.Count} widgets)");
    }

    private static TextBlock Head(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 11.5,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 100,
        Foreground = Theme.B(Theme.Current.Text2),
        Margin = new Thickness(12, 14, 0, 6),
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

    /// <summary>A widget's row in the list (built once): the gallery's row over a background and mark for the picked one.</summary>
    private Grid Cell(GalleryItem item)
    {
        var p = Theme.Current;
        var row = GalleryCards.Row(item, onboarding: false, installedNow: id => Installed(item, id), changed: () => { }, select: false);
        row.CornerRadius = new CornerRadius(8);
        var back = new Border { CornerRadius = new CornerRadius(8) };
        var mark = new Border
        {
            Width = 3,
            Height = 26,
            CornerRadius = new CornerRadius(1.5),
            Background = Theme.B(p.Accent),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        var cell = new Grid { Children = { back, row, mark } };
        cell.Tapped += (_, _) => Select(item.Slug);
        _cells[item.Slug] = (cell, back, mark);
        return cell;
    }

    /// <summary>Installed or updated from the store: it stays in front; a toast opens the widget.</summary>
    private void Installed(GalleryItem item, string id)
    {
        if (id.Length == 0) Toast(_search, $"{item.Name} installed"); // a file handler: Files uses it now
        else Toast(_search, $"{item.Name} installed", action: ("Open", () => App.ShowWidget(id)));
    }

    private void Select(string? slug)
    {
        _selected = slug;
        foreach (var (key, (_, back, mark)) in _cells)
        {
            var on = key == slug;
            back.Background = on ? Theme.B(Theme.Current.Card2) : null;
            mark.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowDetails();
    }

    /// <summary>The search and the filter tab: shows the rows that match (kept, never rebuilt) and the headings over them.</summary>
    private void Apply()
    {
        var words = _search.Text.Trim();
        bool Matches(GalleryItem i) =>
            (_filter == "all" || (_filter == "installed" ? GalleryCards.IsInstalled(i) : i.Type == _filter))
            && (words.Length == 0
                || i.Name.Contains(words, StringComparison.CurrentCultureIgnoreCase)
                || i.Description.Contains(words, StringComparison.CurrentCultureIgnoreCase)
                || (i.Type ?? "").Contains(words, StringComparison.OrdinalIgnoreCase)
                || (_handlers.TryGetValue(i.Slug, out var h) && Opens(h).Any(n => n.Contains(words.TrimStart('.'), StringComparison.OrdinalIgnoreCase))));
        var anyFeatured = false;
        var anyRest = false;
        foreach (var item in _items)
        {
            var shown = Matches(item);
            _cells[item.Slug].Cell.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (!shown) continue;
            if (item.Featured is not null) anyFeatured = true;
            else anyRest = true;
        }
        _featuredHead.Visibility = anyFeatured ? Visibility.Visible : Visibility.Collapsed;
        _allHead.Visibility = anyRest ? Visibility.Visible : Visibility.Collapsed;
        _none.Visibility = anyFeatured || anyRest ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The picked widget on the right (one element, drawn again when it or its install changes).</summary>
    private void ShowDetails()
    {
        _details.Children.Clear();
        if (_items.FirstOrDefault(i => i.Slug == _selected) is not { } item) return;
        if (_handlers.TryGetValue(item.Slug, out var handler)) { ShowHandler(item, handler); return; }
        var p = Theme.Current;
        var store = WidgetHost.Instance.Store;
        var installed = store.Installed(item);
        var newer = installed is not null && store.UpdateAvailable(installed, item);

        var name = new TextBlock { Text = item.Name, FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) };
        var tags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var t in GalleryCards.Tags(item)) { t.VerticalAlignment = VerticalAlignment.Center; tags.Children.Add(t); }
        var version = GalleryCards.Version(item.Version, newer ? store.InstalledVersion(installed!) : null);
        tags.Children.Add(new TextBlock
        {
            Text = (version.Length > 0 ? version + " · " : "") + "Ships with Crew",
            FontSize = 12.5,
            Foreground = Theme.B(p.Text2),
            VerticalAlignment = VerticalAlignment.Center,
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (installed is null)
        {
            var install = CrewButton("\uE896", "Install", primary: true);
            install.Click += (_, _) => Installed(item, GalleryCards.Install(item, select: false));
            buttons.Children.Add(install);
        }
        else
        {
            var open = CrewButton("\uE8A7", "Open", primary: !newer);
            open.Click += (_, _) => App.ShowWidget(installed.Id);
            buttons.Children.Add(open);
            if (newer)
            {
                var update = CrewButton("\uE896", "Update", primary: true);
                update.Click += (_, _) => { if (GalleryCards.Reinstall(item, select: false) is { } id) Installed(item, id); };
                buttons.Children.Add(update);
            }
            var again = CrewButton("\uE72C", "Reinstall");
            again.Click += (_, _) => { if (GalleryCards.Reinstall(item, select: false) is { } id) Installed(item, id); };
            var remove = CrewButton("\uE74D", "Remove");
            remove.Click += async (_, _) => await GalleryCards.RemoveAsync(item, remove);
            buttons.Children.Add(again);
            buttons.Children.Add(remove);
        }

        var words = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { name, tags, buttons } };
        var top = new Grid { ColumnSpacing = 22 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tile = GalleryCards.Tile(item, 96);
        tile.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(words, 1);
        top.Children.Add(tile);
        top.Children.Add(words);

        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(top);
        body.Children.Add(new Border { Height = 1, Background = Theme.B(p.Border), Margin = new Thickness(0, 18, 0, 8) });
        body.Children.Add(Head("Details"));
        body.Children.Add(new TextBlock { Text = item.Description, FontSize = 14, LineHeight = 22, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text1) });
        body.Children.Add(Head("Uses"));
        var uses = Gallery.Uses(item.Dir);
        if (uses.Count == 0) body.Children.Add(UseLine("\uE72E", "Nothing outside the widget"));
        foreach (var use in uses)
        {
            var (glyph, text) = UseOf(use);
            body.Children.Add(UseLine(glyph, text));
        }
        _details.Children.Add(body);
    }

    /// <summary>The names a handler opens: its extensions, whole file names, and names that start so ("Dockerfile*").</summary>
    private static IEnumerable<string> Opens(FileHandler h) => h.Extensions.Concat(h.Filenames).Concat(h.Prefixes.Select(x => x + "*"));

    /// <summary>A file handler on the right: what it is, Install or Reinstall · Remove, and the files it opens.</summary>
    private void ShowHandler(GalleryItem item, FileHandler h)
    {
        var p = Theme.Current;
        var installed = GalleryCards.IsInstalled(item);
        var name = new TextBlock { Text = item.Name, FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) };
        var tags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var t in GalleryCards.Tags(item)) { t.VerticalAlignment = VerticalAlignment.Center; tags.Children.Add(t); }
        var version = GalleryCards.Version(item.Version, null);
        tags.Children.Add(new TextBlock
        {
            Text = (version.Length > 0 ? version + " · " : "") + "Ships with Crew",
            FontSize = 12.5,
            Foreground = Theme.B(p.Text2),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (!installed)
        {
            var install = CrewButton("\uE896", "Install", primary: true);
            install.Click += (_, _) => Installed(item, GalleryCards.Install(item, select: false));
            buttons.Children.Add(install);
        }
        else
        {
            var again = CrewButton("\uE72C", "Reinstall");
            again.Click += (_, _) => { if (GalleryCards.Reinstall(item, select: false) is { } id) Installed(item, id); };
            var remove = CrewButton("\uE74D", "Remove");
            remove.Click += async (_, _) => await GalleryCards.RemoveAsync(item, remove);
            buttons.Children.Add(again);
            buttons.Children.Add(remove);
        }
        var words = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { name, tags, buttons } };
        var top = new Grid { ColumnSpacing = 22 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tile = GalleryCards.Tile(item, 96);
        tile.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(words, 1);
        top.Children.Add(tile);
        top.Children.Add(words);

        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(top);
        body.Children.Add(new Border { Height = 1, Background = Theme.B(p.Border), Margin = new Thickness(0, 18, 0, 8) });
        body.Children.Add(Head("Details"));
        body.Children.Add(new TextBlock { Text = item.Description, FontSize = 14, LineHeight = 22, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text1) });
        body.Children.Add(Head("Opens"));
        var files = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemHeight = 30 };
        foreach (var n in Opens(h))
        {
            var pill = MergeDialog.Pill(n, Theme.B(p.Card2), Theme.B(p.Text2), caps: false);
            pill.Margin = new Thickness(0, 0, 6, 6);
            files.Children.Add(pill);
        }
        body.Children.Add(files);
        body.Children.Add(Head("Where"));
        body.Children.Add(UseLine(h.IsViewer ? "\uE8A1" : "\uE943",
            h.IsViewer ? h.Editor is null ? "Shows these files in the Git tab's Files, with Code beside Preview for text"
                    : "Shows these files in the Git tab's Files, with Code and its Editor beside Preview"
                : "Colours these files in Files, diffs and pull requests"));
        _details.Children.Add(body);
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

    private static StackPanel UseLine(string glyph, string text) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 10,
        Children =
        {
            new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Theme.B(Theme.Current.Text2) },
            new TextBlock { Text = text, FontSize = 13.5, Foreground = Theme.B(Theme.Current.Text2) },
        },
    };
}
