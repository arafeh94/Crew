using Crew.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A command row's flag (Settings → Projects → Commands' Merge: offered on the merge button of the project's pull requests): its icon is the
/// toggle, tinted in the accent when on, grey when off. A click flips it.
/// </summary>
internal sealed class FlagToggle
{
    private readonly Border _back = new() { CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
    private readonly FontIcon _icon;
    private readonly Button _button;
    private readonly string _name;
    private bool _on;

    public FrameworkElement Root => _back;

    /// <summary>A click flipped it (not a set from code).</summary>
    public event Action<bool>? Toggled;

    public FlagToggle(string glyph, string name, bool on)
    {
        _name = name;
        _icon = new FontIcon { Glyph = glyph, FontSize = 15 };
        _button = IconButton(_icon, name);
        _button.Click += (_, _) =>
        {
            IsChecked = !_on;
            Toggled?.Invoke(_on);
        };
        _back.Child = _button;
        IsChecked = on;
    }

    /// <summary>On or off (the name a CheckBox would have, so saving reads it the same).</summary>
    public bool? IsChecked
    {
        get => _on;
        set
        {
            _on = value == true;
            var p = Theme.Current;
            _back.Background = _on ? Theme.Soft(p.Accent) : null;
            _icon.Foreground = Theme.B(_on ? p.AccentText : p.Text3);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_button, _name + (_on ? " (on)" : " (off)"));
        }
    }
}
