using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Pack: a saved widget into an encrypted .crewwidget where you choose, with a password or not (<see cref="PackPassword"/>):
/// its files, never what it saved or the folders it was given. Unpack: a pack like that (or a .zip, as packs were
/// before) installed as a new widget, opened in its tab. The launcher's Unpack tile and Settings →
/// Widgets ("Your widgets", with Pack on each and Unpack above) use these.
/// </summary>
internal static class WidgetPacks
{
    public const string PackGlyph = "\uEDE1";   // Export
    public const string UnpackGlyph = "\uE8B5"; // Import

    public static async Task PackAsync(FrameworkElement at, string id)
    {
        var store = WidgetHost.Instance.Store;
        var info = store.Get(id);
        // With a password or not, first; then where.
        if (await PackPassword.ForPackAsync(at.XamlRoot, info.Name) is not { } password) return;
        var picker = new Windows.Storage.Pickers.FileSavePicker
        {
            SuggestedFileName = string.Concat(info.Name.Split(Path.GetInvalidFileNameChars())).Trim() is { Length: > 0 } n ? n : "widget",
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads,
        };
        picker.FileTypeChoices.Add("Packed widget", new List<string> { PackCrypto.Extension });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
        if (await picker.PickSaveFileAsync() is not { } file) return;
        try
        {
            await Task.Run(() => store.Pack(id, file.Path, password));
            Log.Write($"widgets: packed {id} into {file.Path}{(password.Length > 0 ? " with a password" : "")}");
            Toast(at, $"Packed {info.Name} into {file.Name}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"widgets: pack {id}: {ex.Message}");
            Toast(at, ex.Message, error: true);
        }
    }

    /// <summary>
    /// Asks for a pack (.crewwidget, or a .zip as packs were before) and installs it as a new widget, asking for its
    /// password when it has one. <paramref name="select"/>: open its tab.
    /// </summary>
    public static async Task<WidgetInfo?> UnpackAsync(FrameworkElement at, bool select)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add(PackCrypto.Extension);
        picker.FileTypeFilter.Add(".zip");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
        if (await picker.PickSingleFileAsync() is not { } file) return null;
        return await UnpackFileAsync(at, file.Path, select);
    }

    /// <summary>
    /// Installs the pack at <paramref name="path"/> as a new widget, asking for its password when it has one: Unpack's
    /// pick, or a .crewwidget double-clicked in Explorer (<see cref="App.OpenWidgetPacks"/>).
    /// </summary>
    public static async Task<WidgetInfo?> UnpackFileAsync(FrameworkElement at, string path, bool select)
    {
        try
        {
            var store = WidgetHost.Instance.Store;
            var info = PackCrypto.NeedsPassword(path)
                ? await PackPassword.ToUnpackAsync(at.XamlRoot, Path.GetFileName(path), password => Task.Run(() => store.Unpack(path, password)))
                : await Task.Run(() => store.Unpack(path));
            if (info is null) return null; // cancelled at the password
            Log.Write($"widgets: unpacked {info.Id} ({info.Name}) from {path}");
            App.ShowInstalledWidget(info.Id, select);
            Toast(at, $"Unpacked {info.Name}");
            return info;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Log.Write($"widgets: unpack {path}: {ex.Message}");
            Toast(at, ex.Message, error: true);
            return null;
        }
    }

    /// <summary>
    /// Settings → Widgets: "Your widgets" with Unpack, then a row with Pack per widget built here or unpacked (the
    /// ready-made ones are in the list below it). Rows are kept by id and brought up to date in place when the list
    /// shows again or after an unpack.
    /// </summary>
    public static UIElement List()
    {
        var p = Theme.Current;
        var store = WidgetHost.Instance.Store;
        var title = new TextBlock
        {
            Text = "YOUR WIDGETS",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 120,
            Foreground = Theme.B(p.Text2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var unpack = CrewButton(UnpackGlyph, "Unpack");
        var head = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } },
            Children = { title, unpack },
        };
        Grid.SetColumn(unpack, 1);

        var list = new StackPanel();
        var box = new Border
        {
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = list,
        };
        var none = new TextBlock
        {
            Text = "No widgets of your own yet. Build one from the launcher, or unpack one.",
            FontSize = 12.5,
            Foreground = Theme.B(p.Text2),
        };
        var rows = new Dictionary<string, (Border Row, TextBlock Name, FontIcon Icon)>();

        void Sync()
        {
            var saved = store.Saved().Where(w => w.Gallery is null or WidgetStore.Unpacked).ToList();
            foreach (var gone in rows.Keys.Except(saved.Select(w => w.Id)).ToList())
            {
                list.Children.Remove(rows[gone].Row);
                rows.Remove(gone);
            }
            foreach (var w in saved)
            {
                if (rows.TryGetValue(w.Id, out var r))
                {
                    if (r.Name.Text != w.Name) r.Name.Text = w.Name;
                    if (r.Icon.Glyph != w.Icon) r.Icon.Glyph = w.Icon;
                    continue;
                }
                rows[w.Id] = Row(w);
                list.Children.Add(rows[w.Id].Row);
            }
            for (var i = 0; i < list.Children.Count; i++)
                ((Border)list.Children[i]).BorderThickness = new Thickness(0, i == 0 ? 0 : 1, 0, 0);
            box.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            none.Visibility = rows.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        (Border, TextBlock, FontIcon) Row(WidgetInfo w)
        {
            var icon = new FontIcon { Glyph = w.Icon, FontSize = 16, Foreground = Theme.B(p.Text1) };
            var tile = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(8),
                Background = Theme.B(p.Card2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = icon,
            };
            var name = new TextBlock { Text = w.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextTrimming = TextTrimming.CharacterEllipsis };
            var source = new TextBlock
            {
                Text = w.Gallery is null ? "Built by you" : "Unpacked",
                FontSize = 12.5,
                Foreground = Theme.B(p.Text2),
            };
            var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { name, source } };
            var pack = CrewButton(PackGlyph, "Pack");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pack, "Pack " + w.Name);
            var id = w.Id;
            pack.Click += async (_, _) =>
            {
                pack.IsEnabled = false;
                try { await PackAsync(pack, id); }
                finally { pack.IsEnabled = true; }
            };
            var grid = new Grid { ColumnSpacing = 14, Padding = new Thickness(16, 11, 14, 11) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(words, 1);
            Grid.SetColumn(pack, 2);
            grid.Children.Add(tile);
            grid.Children.Add(words);
            grid.Children.Add(pack);
            return (new Border { Child = grid, BorderBrush = Theme.B(p.Border) }, name, icon);
        }

        unpack.Click += async (_, _) =>
        {
            unpack.IsEnabled = false;
            try { if (await UnpackAsync(unpack, select: false) is not null) Sync(); }
            finally { unpack.IsEnabled = true; }
        };
        Sync();
        var root = new StackPanel { Spacing = 10, Children = { head, box, none } };
        root.Loaded += (_, _) => Sync(); // widgets built, renamed or removed while Settings was away
        return root;
    }
}
