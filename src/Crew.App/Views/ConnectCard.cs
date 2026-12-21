using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A Microsoft feature's first use, or why it can't work yet (the Teams chats, the Teams calendar): its icon in a soft
/// accent circle, a title, a line on why, and the one thing to do (Connect, Settings, Retry). One look for every such
/// card. The button is off while its action runs (Microsoft's window opens from that click, never on its own).
/// </summary>
internal sealed class ConnectCard
{
    private readonly TextBlock _body;
    private readonly Button _go;
    private Func<Task>? _action;
    private bool _busy;

    public ConnectCard(string glyph, string title)
    {
        var t = Theme.Current;
        var badge = new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(26),
            Background = Theme.Soft(t.Accent),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new FontIcon { Glyph = glyph, FontSize = 22, Foreground = Theme.B(t.AccentText) },
        };
        var heading = new TextBlock
        {
            Text = title,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.B(t.Text1),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _body = new TextBlock
        {
            FontSize = 13,
            Foreground = Theme.B(t.Text2),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 280,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _go = CrewButton(glyph, "Connect", primary: true);
        _go.HorizontalAlignment = HorizontalAlignment.Center;
        _go.Click += async (_, _) => await RunAsync();
        Root = new StackPanel
        {
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(16),
            Children = { badge, heading, _body, _go },
        };
    }

    public FrameworkElement Root { get; }

    /// <summary>The words, and the button's icon, label and action.</summary>
    public void Set(string body, string glyph, string label, Func<Task> action)
    {
        _body.Text = body;
        Relabel(_go, glyph, label);
        _action = action;
    }

    /// <summary>The words, and a button that only goes somewhere (Settings).</summary>
    public void Set(string body, string glyph, string label, Action action) =>
        Set(body, glyph, label, () => { action(); return Task.CompletedTask; });

    private async Task RunAsync()
    {
        if (_busy || _action is not { } action) return;
        _busy = true;
        _go.IsEnabled = false;
        try { await action(); }
        finally
        {
            _busy = false;
            _go.IsEnabled = true;
        }
    }
}
