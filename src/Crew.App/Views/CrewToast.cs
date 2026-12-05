using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Crew's one toast: a message card at the bottom of the window, with any number of buttons (Undo, Pick, More …).
/// Only one shows at a time (a new one replaces it). It stays long enough to read — about 4 s for a few words, up to
/// 8 s for a sentence, 7 s for an error, 10 s with buttons — and while the pointer is on it, it doesn't go. The first
/// button is filled in the theme's accent, any others are accent text; a click runs it and closes the toast; with
/// buttons there's also a close (×).
/// Every message in Crew goes through here (<see cref="WindowHelpers.Toast"/> calls it).
/// </summary>
public static class CrewToast
{
    /// <summary>A toast's button: a short label and what it does.</summary>
    public sealed record Button(string Label, Action Run);

    private static Popup? _current;

    public static void Show(FrameworkElement anyInWindow, string text, bool error = false, params Button[] buttons) =>
        Open(anyInWindow, text, error, corner: false, buttons);

    /// <summary>The same toast in the window's bottom-right corner (Auto's answers, beside the work rather than over it).</summary>
    public static void ShowInCorner(FrameworkElement anyInWindow, string text, bool error = false, params Button[] buttons) =>
        Open(anyInWindow, text, error, corner: true, buttons);

    private static void Open(FrameworkElement anyInWindow, string text, bool error, bool corner, Button[] buttons)
    {
        if (anyInWindow.XamlRoot is not { } root) return;
        if (_current is { } old) old.IsOpen = false;
        var p = Crew.App.Services.Theme.Current;

        var message = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Crew.App.Services.Theme.B(error ? p.Critical : p.Text1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(message);
        var card = new Border
        {
            Background = Crew.App.Services.Theme.B(p.Card),
            BorderBrush = error ? Hex(p.Critical, 0x80) : Crew.App.Services.Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 8, buttons.Length > 0 ? 8 : 16, 8),
            MaxWidth = Math.Max(240, root.Size.Width - 64),
            Child = row,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) },
        };
        message.MaxWidth = Math.Max(160, card.MaxWidth - 40 - buttons.Length * 90 - (buttons.Length > 0 ? 40 : 0));
        var popup = new Popup { XamlRoot = root, Child = card, IsHitTestVisible = true };

        void Close()
        {
            if (!popup.IsOpen) return;
            popup.IsOpen = false;
            if (_current == popup) _current = null;
        }
        for (var n = 0; n < buttons.Length; n++)
        {
            var b = buttons[n];
            var button = new Microsoft.UI.Xaml.Controls.Button
            {
                Content = b.Label,
                Padding = new Thickness(10, 0, 10, 1),
                Height = 28, // as tall as the close (×): a compact action, not a big block
                MinHeight = 0,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            // The first button is the toast's action: filled in the theme's accent. Any others are accent text,
            // tinted with the accent on hover.
            if (n == 0)
            {
                Style(button, ButtonKind.Contained);
                button.Translation = default; // flat inside the card: no raised shadow
                button.Shadow = null;
            }
            else
            {
                Paint(button, Hex(p.Page, 0), Hex(p.Accent, 0x26), Hex(p.Accent, 0x40), Hex(p.AccentText), Hex(p.AccentText), Hex(p.Page, 0), Hex(p.Page, 0));
                button.CornerRadius = new CornerRadius(4);
            }
            var run = b.Run;
            button.Click += (_, _) => { Close(); run(); };
            row.Children.Add(button);
        }
        if (buttons.Length > 0)
        {
            var close = new Microsoft.UI.Xaml.Controls.Button
            {
                Content = new FontIcon { Glyph = "", FontSize = 11 },
                Width = 28, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Style(close, ButtonKind.Text);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Close");
            close.Click += (_, _) => Close();
            row.Children.Add(close);
        }

        card.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        popup.HorizontalOffset = corner ? Math.Max(16, root.Size.Width - card.DesiredSize.Width - 24) : (root.Size.Width - card.DesiredSize.Width) / 2;
        popup.VerticalOffset = root.Size.Height - card.DesiredSize.Height - (corner ? 24 : 32);
        popup.IsOpen = true;
        _current = popup;

        // How long it stays: enough to read, longer with buttons; the pointer on it holds it.
        var stay = TimeSpan.FromMilliseconds(buttons.Length > 0 ? 10000 : error ? 7000 : Math.Clamp(2500 + text.Length * 50, 4000, 8000));
        var hovered = false;
        card.PointerEntered += (_, _) => hovered = true;
        card.PointerExited += (_, _) => hovered = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var left = stay;
        timer.Tick += async (_, _) =>
        {
            if (!popup.IsOpen) { timer.Stop(); return; }
            if (hovered) return;
            left -= timer.Interval;
            if (left > TimeSpan.Zero) return;
            timer.Stop();
            card.Opacity = 0;
            await Task.Delay(200);
            Close();
        };
        timer.Start();
    }
}
