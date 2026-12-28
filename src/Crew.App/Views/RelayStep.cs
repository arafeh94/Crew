using Crew.App.Services;
using Crew.Core.Ai;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The first step of setup: one button that gets Relay and connects it (<see cref="RelayStart"/>), what it is doing, and for
/// someone without an AI three ways to get one. Every state shows and hides the same elements, in place.
/// </summary>
internal sealed class RelayStep
{
    private readonly RelayStart _start;
    private readonly StackPanel _root = new() { Spacing = 14 };
    private readonly ProgressBar _bar = new() { Minimum = 0, Maximum = 1, CornerRadius = new CornerRadius(2) };
    private readonly Row _download = new(), _install = new(), _connect = new(), _find = new(), _relay = new(), _ai = new();
    private readonly StackPanel _rows = new() { Spacing = 12 }, _pick = new() { Spacing = 10 };
    private readonly Button _setup = CrewButton("", "Setup", primary: true);
    private readonly TextBlock _first = Words("", Theme.Current.Text2), _why = Words("", Theme.Current.Text1), _pickWhy = Words("", Theme.Current.CriticalText);
    private readonly Border _failed, _signing;
    private readonly Button _open = CrewButton("", "Open again");
    private readonly TextBlock _finish = Words("", Theme.Current.Text1);
    private bool _had; // Relay was on this PC before this run: nothing to download or install

    public UIElement Root => _root;

    /// <summary>Next is allowed: an AI answers through Relay.</summary>
    public bool Ready => _start.Now.At == RelayStart.At.Ready;

    public IReadOnlyList<FoundAi> Found => _start.Found;

    /// <summary>On the UI thread, after each change.</summary>
    public event Action? Changed;

    public RelayStep(RelayStart start)
    {
        _start = start;
        var t = Theme.Current;
        _had = RelayStart.Here;
        _bar.Foreground = Theme.B(t.Accent);
        AutomationProperties.SetName(_bar, "Setting up Relay");
        _setup.HorizontalAlignment = HorizontalAlignment.Left;
        _setup.Click += (_, _) => Run();
        foreach (var r in (Row[])[_download, _install, _connect, _find, _relay, _ai]) _rows.Children.Add(r.Root);

        var again = CrewButton("", "Retry", primary: true);
        again.HorizontalAlignment = HorizontalAlignment.Left;
        again.Click += (_, _) => Run();
        _failed = Box(t.Critical, new StackPanel { Spacing = 12, Children = { _why, again } });

        var choices = new StackPanel();
        choices.Children.Add(Choice("Claude", "Needs a paid Claude plan", "Sign in", AiHelp.Claude, first: true));
        choices.Children.Add(Choice("Codex", "Works with any ChatGPT account, free ones too", "Sign in", AiHelp.Codex));
        choices.Children.Add(Choice("Free model", "DeepSeek through OpenCode. No account, but with limits", "Use", AiHelp.Free));
        var look = CrewButton("", "Retry", text: true);
        look.Click += (_, _) => _ = _start.LookAsync();
        var other = Words("Signed in to another AI yourself?", t.Text2);
        other.VerticalAlignment = VerticalAlignment.Center;
        _pick.Children.Add(Words("Pick one. Crew installs it if needed and opens the sign-in page in your browser.", t.Text2));
        _pick.Children.Add(new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = Theme.B(t.Border), Background = Theme.B(t.Card2), Child = choices });
        _pick.Children.Add(_pickWhy);
        _pick.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { other, look } });

        _open.Click += (_, _) => _ = _start.GetAsync(_start.Now.Ai);
        var cancel = CrewButton("", "Cancel", text: true);
        cancel.Click += (_, _) => _start.Cancel();
        _signing = Box(null, new StackPanel { Spacing = 12, Children = { _finish, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _open, cancel } } } });

        foreach (var e in (UIElement[])[_setup, _bar, _rows, _first, _failed, _pick, _signing]) _root.Children.Add(e);
        _start.Changed += () => _root.DispatcherQueue.TryEnqueue(Show);
        Show();
        if (_start.Connected) Run(); // set up before: shown as it is now, without a press
    }

    private void Run()
    {
        _had = RelayStart.Here;
        _ = _start.RunAsync();
    }

    private void Show()
    {
        var now = _start.Now;
        var working = now.At == RelayStart.At.Working;
        var parts = working || now.At is RelayStart.At.Ready or RelayStart.At.Failed;
        See(_setup, now.At == RelayStart.At.Start);
        See(_bar, working);
        _bar.Value = now.Done;
        See(_rows, now.At != RelayStart.At.Start);
        foreach (var (row, part, todo, doing, done, failed) in (IEnumerable<(Row, RelayStart.Part, string, string, string, string)>)
        [
            (_download, RelayStart.Part.Download, "Download Relay", "Downloading Relay", "Relay downloaded", "Couldn't download Relay"),
            (_install, RelayStart.Part.Install, "Install Relay", "Installing Relay", "Relay installed", "Couldn't install Relay"),
            (_connect, RelayStart.Part.Connect, "Connect to Crew", "Connecting to Crew", "Connected to Crew", "Couldn't connect Relay to Crew"),
            (_find, RelayStart.Part.Find, "Find your AI", "Looking for your AI", "Found " + RelaySetup.List(_start.Found), "Couldn't look for your AI"),
        ])
        {
            See(row.Root, parts && !(_had && part < RelayStart.Part.Connect));
            if (now.At == RelayStart.At.Ready || part < now.Part) row.Set(Mark.Done, done);
            else if (part > now.Part) row.Set(Mark.Todo, todo);
            else row.Set(working ? Mark.Now : Mark.Failed, working ? doing : failed);
        }

        var ai = now.At is RelayStart.At.NoAi or RelayStart.At.SigningIn;
        See(_relay.Root, ai);
        See(_ai.Root, ai);
        _relay.Set(Mark.Done, "Relay is ready");
        var name = now.Ai switch { AiHelp.Claude => "Claude", AiHelp.Codex => "Codex", _ => "OpenCode" };
        if (now.At == RelayStart.At.SigningIn) _ai.Set(Mark.Now, now.Installing || now.Ai == AiHelp.Free ? "Getting " + name : "Signing in to " + name);
        else _ai.Set(Mark.Warning, "No AI is signed in");

        See(_first, now.At == RelayStart.At.Ready);
        _first.Text = _start.Found.Count == 0 ? "" : $"Crew uses {_start.Found[0].Name} first. You can change that in Settings → Relay.";
        See(_failed, now.At == RelayStart.At.Failed);
        _why.Text = now.Problem ?? "";
        See(_pick, now.At == RelayStart.At.NoAi);
        See(_pickWhy, now.At == RelayStart.At.NoAi && now.Problem is not null);
        _pickWhy.Text = now.Problem ?? "";
        See(_signing, now.At == RelayStart.At.SigningIn);
        var browser = !now.Installing && now.Ai != AiHelp.Free;
        _finish.Text = browser ? "Finish signing in in your browser. Crew continues by itself after that." : $"Crew is getting {name}. This can take a few minutes.";
        See(_open, browser);
        Changed?.Invoke();
    }

    private static void See(UIElement e, bool on) => e.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    private static TextBlock Words(string text, string color) => new() { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(color) };

    private static Border Box(string? color, UIElement child)
    {
        var t = Theme.Current;
        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 16, 12),
            BorderThickness = new Thickness(1),
            Background = color is null ? Theme.B(t.Card2) : Theme.Soft(color),
            BorderBrush = color is null ? Theme.B(t.Border) : Theme.B(color, 0x55),
            Child = child,
        };
    }

    private Border Choice(string name, string about, string action, AiHelp ai, bool first = false)
    {
        var t = Theme.Current;
        var button = CrewButton("", action);
        AutomationProperties.SetName(button, $"{action}: {name}");
        button.Click += (_, _) => _ = _start.GetAsync(ai);
        Grid.SetColumn(button, 1);
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new StackPanel
        {
            Spacing = 3,
            Children = { new TextBlock { Text = name, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.B(t.Text1) }, Words(about, t.Text2) },
        });
        grid.Children.Add(button);
        return new Border { Padding = new Thickness(16, 12, 16, 12), BorderBrush = Theme.B(t.Border), BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0), Child = grid };
    }

    private enum Mark { Todo, Now, Done, Warning, Failed }

    /// <summary>A line of the list: its mark and its words, changed in place.</summary>
    private sealed class Row
    {
        private readonly FontIcon _icon = new() { FontSize = 13 };
        private readonly Ellipse _ring = new() { Width = 10, Height = 10 };
        private readonly TextBlock _words = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap };

        public Grid Root { get; } = new() { ColumnSpacing = 10 };

        public Row()
        {
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_words, 1);
            Root.Children.Add(_icon);
            Root.Children.Add(_ring);
            Root.Children.Add(_words);
        }

        public void Set(Mark mark, string words)
        {
            var t = Theme.Current;
            var ring = mark is Mark.Todo or Mark.Now;
            See(_ring, ring);
            See(_icon, !ring);
            _ring.Stroke = Theme.B(mark == Mark.Now ? t.AccentText : t.Text3);
            _ring.StrokeThickness = mark == Mark.Now ? 2 : 1.4;
            _icon.Glyph = mark switch { Mark.Done => "\uE73E", Mark.Failed => "\uE711", _ => "\uE7BA" };
            _icon.Foreground = Theme.B(mark switch { Mark.Done => t.Success, Mark.Failed => t.Critical, _ => t.Warning });
            _words.Foreground = Theme.B(mark == Mark.Todo ? t.Text2 : t.Text1);
            AutomationProperties.SetLiveSetting(_words, mark == Mark.Todo ? AutomationLiveSetting.Off : AutomationLiveSetting.Polite);
            _words.Text = words;
        }
    }
}
