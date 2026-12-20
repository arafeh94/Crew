using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The small box that asks for a name: a title, the name (typed, or given to edit with part of it picked), a line under
/// it (a note, or why the name won't do), and one button; Enter does the same. The one name box everywhere: New branch,
/// and the Git tab's Files (New file, New folder, Rename).
/// </summary>
internal sealed class NameBox
{
    private readonly TextBox _name;
    private readonly TextBlock _line = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 280 };
    private readonly Button _go;
    private readonly Func<string, string?>? _problem;
    private string _start = "";
    private (int Start, int Length)? _pick;
    private string _note = "";
    private bool _busy;

    public Flyout Flyout { get; }

    /// <summary>Called with the name (trimmed) when it's fine: the box closes first.</summary>
    public Func<string, Task>? Done { get; set; }

    /// <summary>The line under the name while nothing is wrong with it ("" none).</summary>
    public string Note
    {
        get => _note;
        set { _note = value; Show(null); }
    }

    /// <param name="typed">Changes the text as it's typed (New branch: a space turns into "-").</param>
    /// <param name="problem">Why a name won't do (null: it will), shown under it as it's typed.</param>
    public NameBox(string title, string placeholder, string button, Func<string, string?>? problem = null, Func<string, string>? typed = null)
    {
        _problem = problem;
        _name = new TextBox { PlaceholderText = placeholder, Width = 280, IsSpellCheckEnabled = false };
        _go = CrewButton("", button, primary: true);
        if (typed is not null)
            _name.TextChanged += (_, _) =>
            {
                var kept = typed(_name.Text);
                if (kept == _name.Text) return;
                var caret = Math.Max(0, _name.SelectionStart - (_name.Text.Length - kept.Length));
                _name.Text = kept;
                _name.SelectionStart = Math.Min(caret, kept.Length);
            };
        _name.TextChanged += (_, _) =>
        {
            var text = _name.Text.Trim();
            _go.IsEnabled = text.Length > 0;
            Show(text.Length == 0 ? null : _problem?.Invoke(text));
        };
        Flyout = new Flyout
        {
            Content = new StackPanel
            {
                Spacing = 10,
                Children = { new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 15, Foreground = Theme.B(Theme.Current.Text1) }, _name, _line, _go },
            },
        };
        Flyout.Opening += (_, _) =>
        {
            _name.Text = _start;
            _go.IsEnabled = _start.Trim().Length > 0;
            Show(null);
        };
        Flyout.Opened += (_, _) =>
        {
            _name.Focus(FocusState.Programmatic);
            if (_pick is { } p) _name.Select(p.Start, Math.Min(p.Length, _name.Text.Length - p.Start));
            else _name.SelectAll();
        };
        Flyout.Closed += (_, _) => (_start, _pick) = ("", null);
        _go.Click += async (_, _) => await Go();
        _name.KeyDown += async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            await Go();
        };
    }

    /// <summary>Opens at an element, with a name to start from and the part of it picked (the name before its extension).</summary>
    public void ShowAt(FrameworkElement at, string start = "", (int Start, int Length)? pick = null)
    {
        (_start, _pick) = (start, pick);
        Flyout.ShowAt(at);
    }

    private void Show(string? problem)
    {
        _line.Text = problem ?? _note;
        _line.Foreground = Theme.B(problem is null ? Theme.Current.Text2 : Theme.Current.CriticalText);
        _line.Visibility = _line.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task Go()
    {
        var text = _name.Text.Trim();
        if (text.Length == 0 || _busy) return;
        if (_problem?.Invoke(text) is { } why) { Show(why); return; }
        Flyout.Hide();
        if (Done is null) return;
        _busy = true;
        try { await Done(text); }
        finally { _busy = false; }
    }
}
