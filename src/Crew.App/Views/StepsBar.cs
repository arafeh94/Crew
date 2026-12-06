using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// The numbered steps over an agent's work (a widget: Build, Try it, Save; Self heal: Heal, Restart, Check, Pull
/// request): a dot per step, checked once done, the current one in the accent colour. Built once; <see cref="Set"/>
/// repaints the dots in place.
/// </summary>
internal sealed class StepsBar
{
    private readonly (Border Dot, FontIcon Check, TextBlock Number, TextBlock Label)[] _steps;

    public StackPanel Root { get; } = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 20,
        Padding = new Thickness(24, 16, 24, 12),
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    public StepsBar(params string[] names)
    {
        _steps = new (Border, FontIcon, TextBlock, TextBlock)[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var number = new TextBlock { Text = (i + 1).ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var check = new FontIcon { Glyph = "", FontSize = 11, Visibility = Visibility.Collapsed };
            var dot = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = new Grid { Children = { number, check } } };
            var label = new TextBlock { Text = names[i], FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            Root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { dot, label } });
            _steps[i] = (dot, check, number, label);
        }
        Set(0);
    }

    /// <summary>
    /// Lights step <paramref name="current"/> and checks the ones before it. <paramref name="allDone"/>: every step
    /// checked. A negative <paramref name="current"/>: none lit or checked (it ended without finishing).
    /// </summary>
    public void Set(int current, bool allDone = false)
    {
        var p = Theme.Current;
        for (var i = 0; i < _steps.Length; i++)
        {
            var (dot, check, number, label) = _steps[i];
            var done = allDone || i < current;
            var now = !allDone && i == current;
            dot.Background = done ? Theme.B(p.Success) : now ? Theme.B(p.Accent) : Theme.B(p.Card);
            dot.BorderBrush = done ? Theme.B(p.Success) : now ? Theme.B(p.Accent) : Theme.B(p.Border);
            check.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
            number.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
            check.Foreground = Theme.B(Theme.TextOn(p.Success));
            number.Foreground = now ? Theme.B(p.OnAccent) : Theme.B(p.Text3);
            label.Foreground = now || done ? Theme.B(p.Text1) : Theme.B(p.Text3);
            label.FontWeight = now ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
