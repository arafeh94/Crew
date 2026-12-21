using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Crew's one toast: a message card in the window's bottom-left corner (beside the work, not over the buttons at the
/// bottom centre), with any number of buttons (Undo, Pick, More …).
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

    /// <summary>True for the toast on screen (a dropdown hold, <see cref="RedrawHold"/>, doesn't wait for it).</summary>
    public static bool IsToast(Popup p) => ReferenceEquals(p, _current);

    public static void Show(FrameworkElement anyInWindow, string text, bool error = false, params Button[] buttons)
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

        // How long it stays: enough to read, longer with buttons; the pointer on it holds it.
        Present(popup, card, root, TimeSpan.FromMilliseconds(buttons.Length > 0 ? 10000 : error ? 7000 : Math.Clamp(2500 + text.Length * 50, 4000, 8000)));
    }

    /// <summary>
    /// A message someone sent (a Teams chat), from <paramref name="from"/>: their face, the chat's name, the message,
    /// and a reply box with Send. A click on the message opens the chat (<paramref name="open"/>); Enter or Send
    /// gives the reply to <paramref name="reply"/>, which says whether it went (the toast closes when it did). It
    /// stays while the pointer is on it or the reply box has the focus.
    /// </summary>
    public static void ShowMessage(FrameworkElement anyInWindow, string from, string title, string text, Func<string, Task<bool>> reply, Action open)
    {
        if (anyInWindow.XamlRoot is not { } root) return;
        if (_current is { } old) old.IsOpen = false;
        var p = Crew.App.Services.Theme.Current;
        var name = new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Crew.App.Services.Theme.B(p.Text1),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var when = new TextBlock { Text = "now", FontSize = 11, Foreground = Crew.App.Services.Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        var close = new Microsoft.UI.Xaml.Controls.Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 11 },
            Width = 28, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Style(close, ButtonKind.Text);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Close");
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var face = Avatar(from, 32);
        Grid.SetColumn(name, 1);
        Grid.SetColumn(when, 2);
        Grid.SetColumn(close, 3);
        name.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(face);
        head.Children.Add(name);
        head.Children.Add(when);
        head.Children.Add(close);
        var message = new TextBlock
        {
            Text = text,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Crew.App.Services.Theme.B(p.Text1),
            Margin = new Thickness(42, 0, 0, 0),
        };
        var opener = new Border { Background = Crew.App.Services.Theme.B(p.Card, 0), Child = new StackPanel { Spacing = 4, Children = { head, message } } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(opener, $"{title}: {text}. Open the chat");

        var box = ComposerKit.Prompt("Reply…", 13, 18, 1, 3);
        var (ring, _) = ComposerKit.Frame(box, box, p.Card2, 16, new Thickness(8, 2, 8, 2), 2);
        var send = new Microsoft.UI.Xaml.Controls.Button
        {
            Content = new FontIcon { Glyph = "\uE724", FontSize = 13 },
            Width = 32, Height = 32, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = false,
        };
        Style(send, ButtonKind.Contained);
        send.CornerRadius = new CornerRadius(16);
        send.Translation = default; // flat inside the card: no raised shadow
        send.Shadow = null;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(send, "Send");
        var replyRow = new Grid { ColumnSpacing = 6, Margin = new Thickness(42, 6, 0, 0) };
        replyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        replyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(send, 1);
        replyRow.Children.Add(ring);
        replyRow.Children.Add(send);

        var card = new Border
        {
            Background = Crew.App.Services.Theme.B(p.Card),
            BorderBrush = Crew.App.Services.Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10, 8, 12),
            Width = Math.Min(360, Math.Max(240, root.Size.Width - 64)),
            Child = new StackPanel { Children = { opener, replyRow } },
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) },
        };
        var popup = new Popup { XamlRoot = root, Child = card, IsHitTestVisible = true };
        void Close()
        {
            if (!popup.IsOpen) return;
            popup.IsOpen = false;
            if (_current == popup) _current = null;
        }
        close.Click += (_, _) => Close();
        Pressable(opener, () => { Close(); open(); });
        var sending = false;
        async Task Send()
        {
            var words = box.Text.Trim();
            if (words.Length == 0 || sending) return;
            sending = true;
            send.IsEnabled = box.IsEnabled = false;
            var went = await reply(words);
            sending = false;
            box.IsEnabled = true;
            send.IsEnabled = box.Text.Trim().Length > 0;
            if (went) Close();
        }
        box.TextChanged += (_, _) => send.IsEnabled = !sending && box.Text.Trim().Length > 0;
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            _ = Send();
        };
        send.Click += async (_, _) => await Send();
        var typing = false;
        box.GotFocus += (_, _) => typing = true;
        box.LostFocus += (_, _) => typing = false;
        Present(popup, card, root, TimeSpan.FromSeconds(10), () => typing || sending || box.Text.Trim().Length > 0);
    }

    /// <summary>Puts a toast in the bottom-left corner and closes it after <paramref name="stay"/>, held while the pointer is on it (or <paramref name="held"/> says so).</summary>
    private static void Present(Popup popup, Border card, XamlRoot root, TimeSpan stay, Func<bool>? held = null)
    {
        card.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        popup.HorizontalOffset = 24;
        popup.VerticalOffset = root.Size.Height - card.DesiredSize.Height - 24;
        popup.IsOpen = true;
        _current = popup;

        var hovered = false;
        card.PointerEntered += (_, _) => hovered = true;
        card.PointerExited += (_, _) => hovered = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var left = stay;
        timer.Tick += async (_, _) =>
        {
            if (!popup.IsOpen) { timer.Stop(); return; }
            if (hovered || held?.Invoke() == true) return;
            left -= timer.Interval;
            if (left > TimeSpan.Zero) return;
            timer.Stop();
            card.Opacity = 0;
            await Task.Delay(200);
            if (!popup.IsOpen) return;
            popup.IsOpen = false;
            if (_current == popup) _current = null;
        };
        timer.Start();
    }
}
