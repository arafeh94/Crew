using Crew.App.Services;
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
/// ✓ Installed, which shows Reinstall and Remove on hover or click. Featured widgets first, then the ones not
/// installed, then the installed ones; the first <see cref="Shown"/> rows, then "Show all N widgets". A row changes in
/// place after an install, update or removal. The widget builder, Settings → Widgets and setup all show this one
/// component.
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
        var had = items.ToDictionary(i => i.Slug, i => store.Installed(i) is not null);
        // Featured first, then not installed, then installed; by name within each (the gallery's own order).
        var ordered = items.OrderBy(i => i.Color is null ? 1 : 0).ThenBy(i => had[i.Slug] ? 1 : 0).ToList();

        var count = new TextBlock { FontSize = 12.5, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        void Count()
        {
            var n = items.Count(i => store.Installed(i) is not null);
            count.Text = $"{n} of {items.Count} installed";
            count.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        Count();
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
            if (i >= Shown) row.Visibility = Visibility.Collapsed;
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

        // "Show all 7 widgets": the rest of the rows, in place.
        var more = LinkButton($"Show all {items.Count} widgets");
        more.HorizontalAlignment = HorizontalAlignment.Center;
        more.Visibility = items.Count > Shown ? Visibility.Visible : Visibility.Collapsed;
        more.Click += (_, _) =>
        {
            foreach (var row in list.Children) row.Visibility = Visibility.Visible;
            more.Visibility = Visibility.Collapsed;
        };
        return new StackPanel { Spacing = 10, Children = { head, box, more } };
    }

    private static Border Row(GalleryItem item, bool onboarding, Action<string> installedNow, Action changed)
    {
        var p = Theme.Current;
        var store = WidgetHost.Instance.Store;
        var hex = Hex(item.Color);

        var tile = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Background = hex is null ? Theme.B(p.Card2) : Theme.Soft(hex),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = item.Icon, FontSize = 16, Foreground = Theme.B(hex is null ? p.Text1 : Theme.TextOn(hex)) },
        };
        var name = new TextBlock { Text = item.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center };
        var version = new TextBlock { FontSize = 11.5, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { name } };
        if (hex is not null) line.Children.Add(Tag("Featured", hex));
        if (item.Type is { } type) line.Children.Add(Tag(type, TypeHex(type)));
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
        var install = CrewButton("", "Install");
        var update = CrewButton("", "Update", primary: true);
        var done = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = "", FontSize = 12 },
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
        var reinstall = CrewButton("", "Reinstall", text: true);
        var remove = CrewButton("", "Remove", text: true);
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
        var newer = false;
        var managing = false;
        void Show()
        {
            var plain = installed is not null && !newer;
            install.Visibility = installed is null ? Visibility.Visible : Visibility.Collapsed;
            update.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
            done.Visibility = plain && !managing ? Visibility.Visible : Visibility.Collapsed;
            manage.Visibility = plain && managing ? Visibility.Visible : Visibility.Collapsed;
        }
        void Refresh()
        {
            installed = store.Installed(item);
            newer = installed is not null && store.UpdateAvailable(installed, item);
            version.Text = Version(item.Version, newer ? store.InstalledVersion(installed!) : null);
            Show();
        }
        Refresh();

        if (!onboarding)
        {
            // Hover, not PointerEntered/Exited: those bubble up from Reinstall and Remove, so moving between them
            // "left" the row and swapped ✓ Installed back under the pointer (it flashed).
            Hover(row,
                () => { row.Background = Theme.B(p.Card2, 0x80); managing = true; Show(); },
                () => { row.Background = clear; managing = false; Show(); });
            done.Click += (_, _) => { managing = true; Show(); reinstall.Focus(FocusState.Keyboard); };
        }
        install.Click += (_, _) =>
        {
            var id = store.Install(item.Dir).Id;
            App.ShowInstalledWidget(id, select: !onboarding);
            installedNow(id);
            Refresh();
        };
        void Reinstall()
        {
            if (store.Installed(item) is not { } had) { Refresh(); return; }
            var id = store.Reinstall(had.Id, item.Dir).Id;
            App.ReloadWidget(id, select: !onboarding);
            installedNow(id);
            Refresh();
        }
        update.Click += (_, _) => Reinstall();
        reinstall.Click += (_, _) => Reinstall();
        remove.Click += async (_, _) =>
        {
            if (store.Installed(item) is not { } had) { Refresh(); return; }
            if (!await App.UninstallWidgetAsync(had.Id)) return;
            managing = false;
            Refresh();
            changed();
        };
        return row;
    }

    /// <summary>An accent text link ("Show all 7 widgets").</summary>
    private static Button LinkButton(string text)
    {
        var p = Theme.Current;
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var b = new Button { Content = new TextBlock { Text = text, FontSize = 13 }, Padding = new Thickness(8, 4, 8, 4), MinHeight = 0 };
        Paint(b, clear, Theme.Soft(p.Accent), Theme.Soft(p.Accent), Theme.B(p.AccentText), Theme.B(p.AccentText), clear, clear);
        return b;
    }

    /// <summary>
    /// A small capitals tag beside a widget's name: FEATURED, and its type (GAME, UTILITY, REPORT, CHAT). The text is
    /// the colour made readable on the card; without a colour, the muted text colour.
    /// </summary>
    private static TextBlock Tag(string text, string? hex) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 10.5,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 60,
        Foreground = Theme.B(hex is null ? Theme.Current.Text2 : Theme.TextOn(hex)),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>The theme colour for a widget type's tag; a type Crew doesn't know gets none.</summary>
    private static string? TypeHex(string type) => type switch
    {
        "game" => Theme.Current.Review,
        "chat" => Theme.Current.Info,
        "utility" => Theme.Current.Success,
        "report" => Theme.Current.Warning,
        _ => null,
    };

    /// <summary>"v1.2", or "v1.1 → v1.2" when an installed older version is given; empty without a version.</summary>
    private static string Version(string? shipped, string? installed) =>
        shipped is null ? "" : installed is not null && installed != shipped ? $"v{installed} → v{shipped}" : "v" + shipped;

    /// <summary>The theme colour for a meta.json colour role, or null for a plain row.</summary>
    private static string? Hex(string? role) => role switch
    {
        "accent" => Theme.Current.Accent,
        "success" => Theme.Current.Success,
        "warning" => Theme.Current.Warning,
        "critical" => Theme.Current.Critical,
        "info" => Theme.Current.Info,
        "review" => Theme.Current.Review,
        _ => null,
    };
}
