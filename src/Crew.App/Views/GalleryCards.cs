using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The ready-made widgets shipped in WidgetGallery\, as cards in a grid, each with Install, or Reinstall when it is
/// already installed (fresh files from this build; its saved data and folders stay). Settings → Widgets, setup and
/// the empty widget builder all show this one component.
/// </summary>
internal static class GalleryCards
{
    /// <param name="onboarding">Setup: install in place (stay on the step) and mark the card installed.</param>
    /// <param name="installed">Called with the widget's id after an install or reinstall.</param>
    public static UIElement Build(bool onboarding = false, Action<string>? installed = null)
    {
        var items = Gallery.List(Path.Combine(AppContext.BaseDirectory, "WidgetGallery"));
        if (items.Count == 0) return Text("No ready-made widgets in this build.", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        return new ItemsRepeater
        {
            Layout = new UniformGridLayout
            {
                MinItemWidth = 230,
                MinItemHeight = 132,
                MinRowSpacing = 10,
                MinColumnSpacing = 10,
                MaximumRowsOrColumns = 3, // at most 3 across: five widgets read as 3 + 2, not 4 + 1
                ItemsStretch = UniformGridLayoutItemsStretch.Fill,
            },
            ItemsSource = items.Cast<object>().ToList(),
            ItemTemplate = new RowFactory(o => Card((GalleryItem)o, onboarding, installed)),
        };
    }

    private static UIElement Card(GalleryItem item, bool onboarding, Action<string>? installed)
    {
        var store = WidgetHost.Instance.Store;
        // Installed: Update when this Crew ships a newer copy than the one installed (a widget nobody changed is
        // updated at start; one with edits waits for this click, which replaces them), else Reinstall.
        var existing = store.Installed(item);
        var update = existing is not null && store.UpdateAvailable(existing, item);
        var button = existing is null ? CrewButton("", "Install", primary: true)
            : update ? CrewButton("", "Update", primary: true)
            : CrewButton("", "Reinstall");
        // Its version (meta.json "version"); with an update waiting, the installed one → the new one.
        var version = new TextBlock
        {
            Text = Version(item.Version, update ? store.InstalledVersion(existing!) : null),
            FontSize = 12,
            Foreground = Theme.B(Theme.Current.Text2),
            VerticalAlignment = VerticalAlignment.Center,
        };

        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.VerticalAlignment = VerticalAlignment.Bottom;
        button.Click += (_, _) =>
        {
            string id;
            if (store.Installed(item) is { } had)
            {
                id = store.Reinstall(had.Id, item.Dir).Id;
                App.ReloadWidget(id, select: !onboarding);
            }
            else
            {
                id = store.Install(item.Dir).Id;
                App.ShowInstalledWidget(id, select: !onboarding);
            }
            installed?.Invoke(id);
            version.Text = Version(item.Version, null);
            if (!onboarding) { Relabel(button, "Reinstall"); return; }
            Relabel(button, "Installed");
            button.IsEnabled = false;
        };

        // A featured widget (meta.json "color") gets its own theme colour: icon, tint, border and a badge.
        var hex = Hex(item.Color);
        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                new FontIcon { Glyph = item.Icon, FontSize = 20, VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.B(hex ?? Theme.Current.Accent) },
                Text(item.Name, "BodyStrongTextBlockStyle"),
                version,
            },
        };
        if (hex is not null) title.Children.Add(Badge(hex));
        var description = Text(item.Description, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
        description.TextWrapping = TextWrapping.Wrap;
        description.TextTrimming = TextTrimming.CharacterEllipsis;
        description.MaxLines = 2;

        var grid = new Grid { RowSpacing = 6 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(description, 1);
        Grid.SetRow(button, 2);
        grid.Children.Add(title);
        grid.Children.Add(description);
        grid.Children.Add(button);
        var card = WindowHelpers.Card(grid);
        card.Padding = new Thickness(14);
        if (hex is not null)
        {
            card.Background = Theme.Soft(hex);
            card.BorderBrush = Theme.B(hex, 0x8C);
        }
        return card;
    }

    /// <summary>The theme colour for a meta.json colour role, or null for a plain card.</summary>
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

    private static Border Badge(string hex) => new()
    {
        Background = Theme.B(hex, 0x33),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(7, 1, 7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = "Featured", FontSize = 11, FontWeight = FontWeights.SemiBold, CharacterSpacing = 40, Foreground = Theme.B(hex) },
    };

    /// <summary>"v1.2", or "v1.1 → v1.2" when an installed older version is given; empty without a version.</summary>
    private static string Version(string? shipped, string? installed) =>
        shipped is null ? "" : installed is not null && installed != shipped ? $"v{installed} → v{shipped}" : "v" + shipped;

    private static void Relabel(Button b, string label)
    {
        if (b.Content is StackPanel { Children: [_, TextBlock text] }) text.Text = label.ToUpperInvariant();
    }
}
