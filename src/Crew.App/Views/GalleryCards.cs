using Crew.App.Services;
using Crew.Core.Handlers;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The ready-made widgets shipped in WidgetGallery\, as one compact list: a row per widget (icon tile, name, tags for
/// featured and its type, version, a one-line description) and on the right Install, Update (this Crew ships a newer copy than the installed one), or
/// ✓ Installed, which shows Reinstall and Remove on hover or click. The featured widgets (featured.json), then Open
/// Marketplace (every widget as a card, in its tab: <see cref="WidgetStorePage"/>). A row changes in place
/// after an install, update or removal, here or in another view of the widget. The widget builder, Settings → Widgets
/// and setup all show this one component.
/// </summary>
internal static class GalleryCards
{
    private const int Shown = 5;

    /// <param name="onboarding">Setup: install in place (stay on the step); no Reinstall or Remove.</param>
    /// <param name="installed">Called with the widget's id after an install, update or reinstall.</param>
    /// <param name="heading">The list's heading, shown in capitals.</param>
    public static UIElement Build(bool onboarding = false, Action<string>? installed = null, string heading = "Ready-made widgets")
    {
        var p = Theme.Current;
        var store = WidgetHost.Instance.Store;
        var items = Gallery.List(Path.Combine(AppContext.BaseDirectory, "WidgetGallery"));
        if (items.Count == 0) return new TextBlock { Text = "No ready-made widgets in this build.", Foreground = Theme.B(p.Text2) };
        // The featured widgets, in featured.json's order; the store (Show all) has every one.
        var ordered = items.Where(i => i.Featured is not null).OrderBy(i => i.Featured).ToList();
        if (ordered.Count == 0) ordered = items.Take(Shown).ToList(); // a build without featured.json

        var count = new TextBlock { FontSize = 12.5, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        void Count()
        {
            var n = items.Count(i => store.Installed(i) is not null);
            count.Text = $"{n} of {items.Count} installed";
            count.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        Count();
        Follow(count, _ => Count()); // an install or removal elsewhere (the store) changes the count too
        var title = new TextBlock
        {
            Text = heading.ToUpperInvariant(),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 120,
            Foreground = Theme.B(p.Text2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var head = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
            Children = { title, count },
        };
        Grid.SetColumn(count, 1);

        var list = new StackPanel();
        for (var i = 0; i < ordered.Count; i++)
        {
            var row = Row(ordered[i], onboarding, id => { installed?.Invoke(id); Count(); }, Count);
            if (i > 0) row.BorderThickness = new Thickness(0, 1, 0, 0);
            list.Children.Add(row);
        }
        var box = new Border
        {
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = list,
        };

        // Every widget: the marketplace, in its tab.
        var more = LinkButton("Open Marketplace");
        more.HorizontalAlignment = HorizontalAlignment.Center;
        more.Visibility = items.Count > ordered.Count ? Visibility.Visible : Visibility.Collapsed;
        more.Click += (_, _) => App.OpenWidgetStore();
        return new StackPanel { Spacing = 10, Children = { head, box, more } };
    }

    /// <summary>A gallery widget was installed, updated or removed (by its slug): every view showing it reads it again.</summary>
    private static event Action<string>? Changed;
    private static int _changes;

    /// <summary>
    /// Runs <paramref name="changed"/> with the slug after each install, update or removal while
    /// <paramref name="element"/> is on screen; one that changed while it was away runs once when it's back.
    /// </summary>
    internal static void Follow(FrameworkElement element, Action<string> changed)
    {
        var seen = _changes;
        void On(string slug) { seen = _changes; changed(slug); }
        element.Loaded += (_, _) =>
        {
            Changed -= On;
            Changed += On;
            if (seen != _changes) { seen = _changes; changed(""); }
        };
        element.Unloaded += (_, _) => Changed -= On;
    }

    // ---- File handlers (viewers, language packs): the same rows, installed into the Files tab, not as a widget ----

    /// <summary>A file handler's slug in the Marketplace's list (beside the widgets', which could share a name).</summary>
    internal const string HandlerPrefix = "file:";

    internal static bool IsHandler(GalleryItem item) => item.Slug.StartsWith(HandlerPrefix, StringComparison.Ordinal);

    /// <summary>A file handler as a Marketplace item: its type is its kind (viewer, language).</summary>
    internal static GalleryItem ItemOf(FileHandler h) => new(HandlerPrefix + h.Slug, h.Name, h.Icon, h.Description, h.Dir, h.Color, h.Version, h.Kind, Skill: h.Skill is not null);

    internal static bool IsInstalled(GalleryItem item) =>
        IsHandler(item) ? FileHandlerHost.IsInstalled(item.Slug[HandlerPrefix.Length..]) : WidgetHost.Instance.Store.Installed(item) is not null;

    /// <summary>A file handler installed or removed (its list is read again in the background): every row follows.</summary>
    static GalleryCards() => FileHandlerHost.Changed += () => Raise("");

    private static void InstallHandler(GalleryItem item)
    {
        if (HandlerGallery.Read(item.Dir) is { } h) FileHandlerHost.Install(h);
        Raise(item.Slug);
    }

    internal static void Raise(string slug)
    {
        _changes++;
        Changed?.Invoke(slug);
    }

    // ---- Installs under way: one per widget, whichever view it was started from; every view's button shows it ----

    private sealed class Work
    {
        public string? Label;
    }

    private static readonly Dictionary<string, Work> _work = [];
    private static event Action<string>? WorkChanged;

    /// <summary>The widget is being installed or updated: its buttons wait.</summary>
    internal static bool Busy(GalleryItem item) => _work.ContainsKey(item.Slug);

    /// <summary>What the button says meanwhile ("Downloading 45%"), or null to keep its own label.</summary>
    internal static string? WorkLabel(GalleryItem item) => _work.GetValueOrDefault(item.Slug)?.Label;

    /// <summary>Runs <paramref name="show"/> when <paramref name="element"/> comes on screen and, while it's there, at each step of the widget's install.</summary>
    internal static void FollowWork(FrameworkElement element, GalleryItem item, Action show)
    {
        void On(string slug) { if (slug == item.Slug) show(); }
        element.Loaded += (_, _) =>
        {
            WorkChanged -= On;
            WorkChanged += On;
            show();
        };
        element.Unloaded += (_, _) => WorkChanged -= On;
    }

    private static void Step(GalleryItem item, Work work, string? label)
    {
        if (!ReferenceEquals(_work.GetValueOrDefault(item.Slug), work) || work.Label == label) return; // a late report of one that ended
        work.Label = label;
        WorkChanged?.Invoke(item.Slug);
    }

    /// <summary>A download's percent, said on the UI thread.</summary>
    private sealed class Percent(Action<int> say) : IProgress<int>
    {
        public void Report(int value) => App.RunOnUi(() => say(value));
    }

    /// <summary>
    /// Install, Update and Reinstall, from any view: gets the widget ready (its assets downloaded), puts it in and, while
    /// <paramref name="page"/> (what the click was on, not something an install redraws) is still there, calls
    /// <paramref name="installed"/> with its id ("" for a file handler). A failure is a toast, and changes nothing.
    /// </summary>
    /// <param name="select">Brings the widget's tab to the front, if the user is still on the page.</param>
    internal static async void Get(GalleryItem item, FrameworkElement page, bool select, Action<string> installed)
    {
        try
        {
            if (IsHandler(item))
            {
                InstallHandler(item);
                installed("");
                return;
            }
            if (Busy(item)) return;
            var work = _work[item.Slug] = new Work();
            WorkChanged?.Invoke(item.Slug);
            string? id;
            try { id = await PutInAsync(item, work, page, select); }
            finally
            {
                _work.Remove(item.Slug);
                WorkChanged?.Invoke(item.Slug);
            }
            var here = page.IsLoaded; // before the views follow
            Raise(item.Slug);
            WidgetUpdates.Prune();
            if (id is not null && here) installed(id);
        }
        catch (AssetPackException ex)
        {
            Log.Write($"widgets: {item.Slug}: download: {ex.Message} ({ex.InnerException?.Message})");
            App.Toast($"Couldn't download {item.Name}: {ex.Message}.", error: true);
        }
        catch (Exception ex)
        {
            Log.Write($"widgets: {item.Slug}: install: {ex}");
            App.Toast($"Couldn't install {item.Name}: {ex.Message}", error: true);
        }
    }

    /// <summary>The widget's id once it's in, or null when the one to replace was removed meanwhile.</summary>
    private static async Task<string?> PutInAsync(GalleryItem item, Work work, FrameworkElement page, bool select)
    {
        var store = WidgetHost.Instance.Store;
        var had = store.Installed(item);
        var downloaded = false;
        using var staged = await WidgetUpdates.Installer.PrepareAsync(item, had, new Percent(n =>
        {
            downloaded = true;
            Step(item, work, n < 100 ? $"Downloading {n}%" : "Installing");
        }));
        if (had is not null && store.Find(had.Id) is null) return null;
        var id = had is null ? store.Install(staged).Id : store.Reinstall(had.Id, staged).Id;
        // A download can take minutes: Crew comes to the front only for someone still waiting on the page.
        if (downloaded && !(page.IsLoaded && CrewInFront)) App.AddWidget(id, select: false);
        else if (had is null) App.ShowInstalledWidget(id, select);
        else App.ReloadWidget(id, select);
        return id;
    }

    /// <summary>Uninstalls it, after asking at <paramref name="at"/> (its Remove button). True when it went.</summary>
    internal static async Task<bool> RemoveAsync(GalleryItem item, FrameworkElement at)
    {
        if (IsHandler(item))
        {
            FileHandlerHost.Remove(item.Slug[HandlerPrefix.Length..]);
            Raise(item.Slug);
            return true;
        }
        if (WidgetHost.Instance.Store.Installed(item) is not { } had) { Raise(item.Slug); return false; }
        if (!await App.UninstallWidgetAsync(had.Id, at)) return false;
        Raise(item.Slug);
        WidgetUpdates.Prune();
        return true;
    }

    /// <summary>A widget's or handler's icon on its tile, in its colour (WidgetColors: its own, else one from its id).</summary>
    internal static Border Tile(GalleryItem item, double size) => IconTile(item.Icon, WidgetColors.Of(item.Slug, item.Color), size);

    /// <summary>
    /// The font a widget's icon is in: Segoe Fluent Icons, or Segoe UI Symbol for one that isn't an icon-font glyph
    /// (Sahra's playing card), which the icon fonts draw as an empty box.
    /// </summary>
    internal static FontFamily IconFont(string glyph) =>
        new(glyph.Length > 0 && char.IsHighSurrogate(glyph[0]) ? "Segoe UI Symbol" : "Segoe Fluent Icons,Segoe MDL2 Assets");

    /// <summary>Changes a widget's icon in place, its font with it.</summary>
    internal static void SetIcon(FontIcon icon, string glyph)
    {
        if (icon.Glyph == glyph) return;
        icon.FontFamily = IconFont(glyph);
        icon.Glyph = glyph;
    }

    /// <summary>
    /// An icon on a rounded square tinted with a colour role, the glyph in that colour's text shade: every widget and
    /// handler icon (the Marketplace, Settings' widget lists) is drawn by this.
    /// </summary>
    internal static Border IconTile(string glyph, string role, double size, double? radius = null)
    {
        var hex = Theme.RoleHex(role) ?? Theme.Current.Accent;
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(radius ?? size * 0.22),
            Background = Theme.Soft(hex),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = glyph, FontFamily = IconFont(glyph), FontSize = size * 0.44, Foreground = Theme.B(Theme.TextOn(hex)) },
        };
    }

    /// <summary>
    /// One widget's row: its tile, name, tags and version, a one-line description, and Install, Update or ✓ Installed
    /// (Reinstall · Remove on hover). An install or update brings its tab to the front (not in setup).
    /// </summary>
    internal static Border Row(GalleryItem item, bool onboarding, Action<string> installedNow, Action changed)
    {
        var p = Theme.Current;
        var store = WidgetHost.Instance.Store;
        var tile = Tile(item, 36);
        var name = new TextBlock { Text = item.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center };
        var version = new TextBlock { FontSize = 11.5, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { name } };
        foreach (var t in Tags(item)) line.Children.Add(t);
        line.Children.Add(version);
        var description = new TextBlock
        {
            Text = item.Description,
            FontSize = 12.5,
            Foreground = Theme.B(p.Text2),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { line, description } };

        // The right side shows one of: Install, Update, ✓ Installed, or (hovering or clicking ✓ Installed) Reinstall · Remove.
        var install = CrewButton("\uE896", "Install");
        var update = CrewButton("\uE895", "Update", primary: true);
        var done = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = "\uE73E", FontSize = 12 },
                    new TextBlock { Text = "Installed", FontSize = 12.5, FontWeight = FontWeights.SemiBold },
                },
            },
            Padding = new Thickness(8, 6, 8, 6),
            MinHeight = 0,
            IsHitTestVisible = !onboarding,
        };
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var ok = Theme.B(Theme.TextOn(p.Success));
        Paint(done, clear, clear, clear, ok, ok, clear, clear);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(done, $"{item.Name} is installed: reinstall or remove");
        var reinstall = CrewButton("\uE72C", "Reinstall", text: true);
        var remove = CrewButton("\uE74D", "Remove", text: true);
        var manage = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { reinstall, remove } };
        var actions = new Grid { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Children = { install, update, done, manage } };
        foreach (var e in actions.Children.OfType<FrameworkElement>()) e.HorizontalAlignment = HorizontalAlignment.Right;

        var grid = new Grid { ColumnSpacing = 14, Padding = new Thickness(16, 11, 14, 11) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(words, 1);
        Grid.SetColumn(actions, 2);
        grid.Children.Add(tile);
        grid.Children.Add(words);
        grid.Children.Add(actions);
        var row = new Border { Child = grid, BorderBrush = Theme.B(p.Border), Background = clear };

        // What's installed is read once per change (an update check reads the files), not on every hover.
        WidgetInfo? installed = null;
        var has = false;
        var newer = false;
        var hovering = false;
        void Show()
        {
            var label = WorkLabel(item);
            var plain = has && !newer;
            var managing = hovering || label is not null;
            install.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            update.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
            done.Visibility = plain && !managing ? Visibility.Visible : Visibility.Collapsed;
            manage.Visibility = plain && managing ? Visibility.Visible : Visibility.Collapsed;
            // Being installed: the button it was started with stays, saying how far it is.
            var busy = Busy(item);
            install.IsEnabled = update.IsEnabled = reinstall.IsEnabled = remove.IsEnabled = !busy;
            Relabel(install, "\uE896", label ?? "Install");
            Relabel(update, "\uE895", label ?? "Update");
            Relabel(reinstall, "\uE72C", label ?? "Reinstall");
        }
        void Refresh()
        {
            installed = store.Installed(item);
            has = installed is not null;
            newer = installed is not null && store.UpdateAvailable(installed, item);
            version.Text = Version(item.Version, newer ? store.InstalledVersion(installed!) : null);
            Show();
        }
        Refresh();
        Follow(row, slug => { if (slug.Length == 0 || slug == item.Slug) Refresh(); });

        if (!onboarding)
        {
            // Hover, not PointerEntered/Exited: those bubble up from Reinstall and Remove, so moving between them
            // "left" the row and swapped ✓ Installed back under the pointer (it flashed).
            Hover(row,
                () => { row.Background = Theme.B(p.Card2, 0x80); hovering = true; Show(); },
                () => { row.Background = clear; hovering = false; Show(); });
            done.Click += (_, _) => { hovering = true; Show(); reinstall.Focus(FocusState.Keyboard); };
        }
        // Each action refreshes this row, and every other view of the widget, through Raise.
        FollowWork(row, item, Show);
        foreach (var b in new[] { install, update, reinstall }) b.Click += (_, _) => Get(item, row, !onboarding, installedNow);
        remove.Click += async (_, _) =>
        {
            if (!await RemoveAsync(item, remove)) return;
            hovering = false;
            Show();
            changed();
        };
        return row;
    }

    /// <summary>
    /// The tags beside a widget's name: FEATURED (in its card colour, else the accent), then its type, then SKILL for a
    /// file handler that tells Ask Claude how to read and make its files.
    /// </summary>
    internal static IEnumerable<Border> Tags(GalleryItem item)
    {
        if (item.Featured is not null) yield return Tag("Featured", Hex(item.Color) ?? Theme.Current.Accent);
        if (item.Type is { } type) yield return Tag(type, TypeHex(type));
        if (item.Skill)
        {
            var skill = Tag("Skill", Theme.Current.Review);
            Hint(skill, "Guides Ask Claude");
            yield return skill;
        }
    }

    /// <summary>An accent text link ("Open Marketplace").</summary>
    private static Button LinkButton(string text)
    {
        var p = Theme.Current;
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var b = new Button { Content = new TextBlock { Text = text, FontSize = 13 }, Padding = new Thickness(8, 4, 8, 4), MinHeight = 0 };
        Paint(b, clear, Theme.Soft(p.Accent), Theme.Soft(p.Accent), Theme.B(p.AccentText), Theme.B(p.AccentText), clear, clear);
        return b;
    }

    /// <summary>
    /// A tag beside a widget's name, in Crew's pill (<see cref="MergeDialog.Pill"/>): FEATURED, and its type (GAME,
    /// UTILITY, REPORT, CHAT), tinted with its colour; without a colour, the neutral pill.
    /// </summary>
    private static Border Tag(string text, string? hex) => hex is null
        ? MergeDialog.Pill(text, Theme.B(Theme.Current.Card2), Theme.B(Theme.Current.Text2))
        : MergeDialog.Pill(text, Theme.Soft(hex), Theme.B(Theme.TextOn(hex)));

    /// <summary>The theme colour for a widget type's tag; a type Crew doesn't know gets none.</summary>
    private static string? TypeHex(string type) => type switch
    {
        "game" => Theme.Current.Review,
        "chat" => Theme.Current.Info,
        "utility" => Theme.Current.Success,
        "report" => Theme.Current.Warning,
        HandlerKinds.Viewer => Theme.Current.Info,
        HandlerKinds.Language => Theme.Current.Accent,
        _ => null,
    };

    /// <summary>What it is, in one quiet line: "Game · v1.5"; a file handler that guides Ask Claude adds "Skill".</summary>
    internal static string Meta(GalleryItem item, string? installed) => string.Join(" · ", new[]
    {
        item.Type is { Length: > 0 } t ? char.ToUpperInvariant(t[0]) + t[1..] : "",
        Version(item.Version, installed),
        item.Skill ? "Skill" : "",
    }.Where(x => x.Length > 0));

    /// <summary>"v1.2", or "v1.1 → v1.2" when an installed older version is given; empty without a version.</summary>
    internal static string Version(string? shipped, string? installed) =>
        shipped is null ? "" : installed is not null && installed != shipped ? $"v{installed} → v{shipped}" : "v" + shipped;

    private static string? Hex(string? role) => Theme.RoleHex(role);
}
