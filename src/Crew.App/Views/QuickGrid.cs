using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The top bar's quick switches (repository, branch): a 2x2 grid of initials in the place of the block's icon, the four
/// used most; one click switches, the current one in the accent, its name on a long hover. Four buttons built once;
/// <see cref="Show"/> changes them in place.
/// </summary>
internal sealed class QuickGrid
{
    private const double Cell = 16, Gap = 2;
    private readonly Button[] _cells = new Button[QuickSwitch.GridSize];
    private readonly TextBlock[] _texts = new TextBlock[QuickSwitch.GridSize];
    private readonly string[] _keys = new string[QuickSwitch.GridSize];
    private string _current = "";

    public Grid Root { get; } = new() { Width = Cell * 2 + Gap, Height = Cell * 2 + Gap, RowSpacing = Gap, ColumnSpacing = Gap, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>A cell was clicked: its key (a repository's path, a branch's name).</summary>
    public event Action<string>? Picked;

    public QuickGrid()
    {
        for (var i = 0; i < 2; i++)
        {
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Cell) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Cell) });
        }
        for (var i = 0; i < _cells.Length; i++)
        {
            var at = i;
            _keys[i] = "";
            _texts[i] = new TextBlock { FontSize = 8.5, FontWeight = Microsoft.UI.Text.FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var b = _cells[i] = new Button
            {
                Width = Cell,
                Height = Cell,
                Padding = new Thickness(0),
                MinWidth = 0,
                MinHeight = 0,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Content = _texts[i],
                Visibility = Visibility.Collapsed,
            };
            b.Click += (_, _) => { if (_keys[at].Length > 0 && _keys[at] != _current) Picked?.Invoke(_keys[at]); };
            Grid.SetRow(b, i / 2);
            Grid.SetColumn(b, i % 2);
            Root.Children.Add(b);
        }
    }

    /// <summary>The four (key and name each), the <paramref name="current"/> one lit. Fewer leave their cells empty.</summary>
    public void Show(IReadOnlyList<(string Key, string Name)> items, string current)
    {
        _current = current;
        var p = Theme.Current;
        for (var i = 0; i < _cells.Length; i++)
        {
            var b = _cells[i];
            if (i >= items.Count)
            {
                _keys[i] = "";
                b.Visibility = Visibility.Collapsed;
                continue;
            }
            var (key, name) = items[i];
            var on = key == current;
            var changed = _keys[i] != key || b.Tag as bool? != on;
            _keys[i] = key;
            b.Visibility = Visibility.Visible;
            if (!changed) continue;
            b.Tag = on;
            _texts[i].Text = QuickSwitch.Initials(name);
            _texts[i].Foreground = Theme.B(on ? p.AccentText : p.Text2);
            Hint(b, on ? name + " (current)" : name);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, name);
            if (b.Resources.Count == 0) // Paint sets each key once
                Paint(b, on ? Theme.Soft(p.Accent) : Theme.B(p.Card2), Theme.B(p.Border), Theme.B(p.Border),
                    Theme.B(on ? p.AccentText : p.Text2), Theme.B(p.Text1), Theme.B(on ? p.AccentText : p.Border), Theme.B(p.AccentText));
            else
            {
                b.Background = on ? Theme.Soft(p.Accent) : Theme.B(p.Card2);
                b.BorderBrush = Theme.B(on ? p.AccentText : p.Border);
            }
        }
    }
}
