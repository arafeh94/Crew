using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A tile's pin, one look wherever tiles pin (the widget launcher, a <see cref="GridPicker"/> with pins on): a round pin
/// over the tile's top-right corner, shown while the pointer is on the tile, filled in the accent when pinned and an
/// outline when not; and the same Pin / Unpin in the tile's right-click menu (as a tab's Pin tab / Unpin tab). Clicking
/// the pin toggles it and is not a click on the tile.
/// </summary>
internal static class TilePin
{
    /// <summary>
    /// Puts the menu on <paramref name="tile"/> and returns the pin, for the caller to lay over the tile's corner.
    /// <paramref name="pinned"/> is asked each time the pin or the menu shows, so it follows pins changed elsewhere.
    /// </summary>
    public static Button Attach(FrameworkElement tile, Func<bool> pinned, Action toggle, string pinLabel, string unpinLabel)
    {
        var p = Theme.Current;
        var icon = new FontIcon { FontSize = 12 };
        var pin = new Button
        {
            Content = icon,
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed,
            IsTabStop = false, // the keyboard has the tile's menu (Shift+F10)
        };
        var clear = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Paint(pin, clear, Hex(p.Text1, 0x14), Hex(p.Text1, 0x24), Hex(p.Text2), Hex(p.Text1), clear, clear);
        NameHint(pin);
        void Show()
        {
            var on = pinned();
            icon.Glyph = on ? "\uE841" : "\uE718";
            icon.Foreground = Theme.B(on ? p.Accent : p.Text2);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pin, on ? unpinLabel : pinLabel);
        }
        void Toggle()
        {
            toggle();
            Show(); // as the owner has it now
        }
        pin.Tapped += (_, e) => e.Handled = true; // not a pick of the tile
        pin.Click += (_, _) => Toggle();
        Hover(tile, () => { Show(); pin.Visibility = Visibility.Visible; }, () => pin.Visibility = Visibility.Collapsed);

        var menuItem = MenuItem(pinLabel, Toggle); // its words and icon follow the pin as the menu opens
        var menu = new MenuFlyout { Items = { menuItem } };
        menu.Opening += (_, _) =>
        {
            var on = pinned();
            menuItem.Text = on ? unpinLabel : pinLabel;
            menuItem.Icon = new FontIcon { Glyph = on ? "\uE77A" : "\uE718" }; // as a tab's Pin tab / Unpin tab
        };
        tile.ContextFlyout = menu;
        return pin;
    }
}
