using Crew.App.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Foundation;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The small box that asks for a name: a title, the name (typed, or given to edit with part of it picked), a line under
/// it (a note, or why the name won't do), and one button; Enter does the same. The one box that asks for a name where no
/// row shows it yet: New branch, the Git tab's Files (New file, New folder and Rename only when the tree can't show the row),
/// Pull Requests' Save view. Renaming something a list or tree shows is done in its row (<see cref="InlineRename"/>).
/// It opens at the button or row that asked, or in the middle of the page when a key did (Ctrl+N in Files). With
/// <see cref="Blank"/> nothing typed is fine too: the name it then takes shows as the placeholder.
/// </summary>
internal sealed class NameBox
{
    /// <summary>The name's width; the box is this plus the popup's padding and border (<see cref="ShowCentred"/>).</summary>
    private const double NameWidth = 280;
    private readonly TextBox _name;
    private readonly string _placeholder;
    private readonly TextBlock _line = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = NameWidth };
    private readonly Button _go;
    private readonly Func<string, string?>? _problem;
    private string _start = "";
    private (int Start, int Length)? _pick;
    private string _note = "";
    private string? _blank;
    private bool _busy;

    public Flyout Flyout { get; }

    /// <summary>Called with the name (trimmed) when it's fine: the box closes first.</summary>
    public Func<string, Task>? Done { get; set; }

    /// <summary>
    /// With nothing typed, the name to take (asked each time the box opens, shown as its placeholder; null: a name must
    /// be typed). New file: the time, "2026-12-21_14-32-05.txt".
    /// </summary>
    public Func<string>? Blank { get; set; }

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
        _placeholder = placeholder;
        _name = new TextBox { PlaceholderText = placeholder, Width = NameWidth, IsSpellCheckEnabled = false };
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
            _go.IsEnabled = text.Length > 0 || _blank is not null;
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
            _blank = Blank?.Invoke();
            _name.PlaceholderText = _blank ?? _placeholder;
            _name.Text = _start;
            _go.IsEnabled = _start.Trim().Length > 0 || _blank is not null;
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

    /// <summary>
    /// Opens in the middle of an element, for a key with no button to hang from (Ctrl+N in Files): to the right of a point
    /// half the box's width left of the middle, which centres it up and down as well.
    /// </summary>
    public void ShowCentred(FrameworkElement over, string start = "")
    {
        (_start, _pick) = (start, null);
        const double wide = NameWidth + 2 * 16 + 2; // the popup's padding (16 a side) and border
        var middle = new Point(Math.Max(0, (over.ActualWidth - wide) / 2), over.ActualHeight / 2);
        Flyout.ShowAt(over, new FlyoutShowOptions { Position = middle, Placement = FlyoutPlacementMode.Right });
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
        if (text.Length == 0) text = _blank ?? ""; // nothing typed: the name the placeholder shows
        if (text.Length == 0 || _busy) return;
        if (_problem?.Invoke(text) is { } why) { Show(why); return; }
        Flyout.Hide();
        if (Done is null) return;
        _busy = true;
        try { await Done(text); }
        finally { _busy = false; }
    }
}
