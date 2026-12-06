using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.AppChanges;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A Self heal or Idea! tab: what was asked, the four steps (Heal or Build, Restart, Check, Pull request) with the one
/// in progress lit, the agent's live steps while a round runs, the card for what the user does next (Restart, It works
/// / Not yet, Try again, Open), and the rounds so far. Each element is built once and changed in place as the change
/// moves on; a new round adds only its own row. The rounds run in <see cref="AppChanges"/>, so closing the tab doesn't
/// stop them.
/// </summary>
internal sealed class AppChangePage
{
    private readonly string _id;
    private readonly bool _heal;
    private readonly Grid _root = new();
    private readonly TextBlock _headline, _branch;
    private readonly (Border Dot, FontIcon Check, TextBlock Number, TextBlock Label)[] _steps = new (Border, FontIcon, TextBlock, TextBlock)[4];

    private readonly AgentTimeline _timeline;
    private readonly Button _stop = CrewButton("", "Stop");
    private readonly StackPanel _working;

    private readonly Border _card;
    private readonly TextBlock _cardTitle, _cardText;
    private readonly TextBox _input = new() { AcceptsReturn = false, TextWrapping = TextWrapping.Wrap };
    private readonly Button _primary = CrewButton("", "Restart", primary: true);
    private readonly Button _secondary = CrewButton("", "Not yet");
    private readonly Button _drop = CrewButton("", "Drop", text: true);
    private Action? _onPrimary, _onSecondary;

    private readonly StackPanel _rounds = new() { Spacing = 10 };
    private readonly TextBlock _roundsHeading;
    private readonly List<TextBlock> _answers = [];

    private AppChange _change;
    private bool _timelineRunning;
    private bool _askingWhatsWrong;

    public UIElement Root => _root;

    public AppChangePage(AppChange change)
    {
        _id = change.Id;
        _change = change;
        _heal = change.Kind == AppChangeKind.Heal;
        var p = Theme.Current;

        var eyebrow = new TextBlock
        {
            Text = _heal ? "SELF HEAL" : "IDEA!",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 200,
            Foreground = Theme.B(p.AccentText),
        };
        _headline = new TextBlock { FontSize = 24, FontWeight = FontWeights.Bold, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap };
        _branch = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text3), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };

        // The four steps, one row: a numbered dot (a check once done) and its name.
        string[] names = _heal ? ["Heal", "Restart", "Check", "Pull request"] : ["Build", "Restart", "Try it", "Pull request"];
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20 };
        for (var i = 0; i < names.Length; i++)
        {
            var number = new TextBlock { Text = (i + 1).ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var check = new FontIcon { Glyph = "", FontSize = 11, Visibility = Visibility.Collapsed };
            var dot = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = new Grid { Children = { number, check } } };
            var label = new TextBlock { Text = names[i], FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            steps.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { dot, label } });
            _steps[i] = (dot, check, number, label);
        }

        // While a round runs: what the agent is doing, and Stop.
        _timeline = new AgentTimeline(_heal ? "Agent Healing" : "Agent Building");
        _stop.HorizontalAlignment = HorizontalAlignment.Center;
        _stop.Click += (_, _) => AppChanges.StopRound(_id);
        _working = new StackPanel { Spacing = 20, Children = { _timeline, _stop } };

        // What the user does next.
        _cardTitle = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap };
        _cardText = new TextBlock { FontSize = 14, Foreground = Theme.B(p.Text2), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        _input.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || !_primary.IsEnabled) return;
            e.Handled = true;
            _onPrimary?.Invoke();
        };
        _input.TextChanged += (_, _) => { if (_askingWhatsWrong) _primary.IsEnabled = _input.Text.Trim().Length > 0; };
        _primary.Click += (_, _) => _onPrimary?.Invoke();
        _secondary.Click += (_, _) => _onSecondary?.Invoke();
        _drop.Click += async (_, _) => await DropAsync();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _primary, _secondary, _drop } };
        _card = Card(new StackPanel { Spacing = 12, Children = { _cardTitle, _cardText, _input, buttons } });
        _card.Padding = new Thickness(20);

        _roundsHeading = new TextBlock { Text = "Rounds", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) };

        var column = new StackPanel
        {
            MaxWidth = 760,
            Padding = new Thickness(24, 48, 24, 40),
            Children =
            {
                eyebrow,
                Gap(_headline, 10),
                Gap(_branch, 6),
                Gap(steps, 24),
                Gap(_working, 32),
                Gap(_card, 28),
                Gap(_roundsHeading, 36),
                Gap(_rounds, 12),
            },
        };
        _root.Children.Add(new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = column });

        // Listening while on screen; coming back reads the change again (it may have moved on meanwhile).
        _root.Loaded += (_, _) =>
        {
            AppChanges.Changed += OnChanged;
            AppChanges.Step += OnStep;
            Apply(AppChanges.Store.Get(_id) ?? _change);
        };
        _root.Unloaded += (_, _) =>
        {
            AppChanges.Changed -= OnChanged;
            AppChanges.Step -= OnStep;
            _timeline.Stop();
            _timelineRunning = false;
        };
        Apply(change);
    }

    private void OnChanged(AppChange change)
    {
        if (change.Id != _id) return;
        var before = _change;
        Apply(change);
        // A round's end or a failed install: said once, as a toast (the card shows what to do next).
        if (change.Phase == before.Phase && change.Error == before.Error) return;
        if (change.Phase == AppChangePhase.Ready && before.Busy) Toast(_root, "Built. Restart Crew to try it.");
        else if (change.Phase == AppChangePhase.Ready && change.Error is { } failed) Toast(_root, "The new Crew didn't install: " + failed, error: true);
        else if (change.Phase == AppChangePhase.Done) Toast(_root, "Pull request opened.");
        else if (change.Phase == AppChangePhase.Stopped && change.Error != AppChangeRunner.StoppedByUser) Toast(_root, "The agent stopped: " + change.Error, error: true);
    }

    private void OnStep(string id, AgentStep step)
    {
        if (id == _id && _timelineRunning) _timeline.Push(step);
    }

    /// <summary>Shows the change as it is now: changes the kept elements in place, and adds rows only for new rounds.</summary>
    private void Apply(AppChange change)
    {
        _change = change;
        var p = Theme.Current;
        _headline.Text = change.Title;
        _branch.Text = $"{change.Branch} · {AppChanges.Clone}";

        // Steps: done ones checked, the current one in the accent colour.
        var current = Current(change);
        var finished = change.Phase is AppChangePhase.Done or AppChangePhase.Nothing;
        for (var i = 0; i < _steps.Length; i++)
        {
            var (dot, check, number, label) = _steps[i];
            var done = change.Phase == AppChangePhase.Done || i < current && !finished;
            var now = i == current && !finished;
            dot.Background = done ? Theme.B(p.Success) : now ? Theme.B(p.Accent) : Theme.B(p.Card);
            dot.BorderBrush = done ? Theme.B(p.Success) : now ? Theme.B(p.Accent) : Theme.B(p.Border);
            check.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
            number.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
            check.Foreground = Theme.B(Theme.TextOn(p.Success));
            number.Foreground = now ? Theme.B(p.OnAccent) : Theme.B(p.Text3);
            label.Foreground = now || done ? Theme.B(p.Text1) : Theme.B(p.Text3);
            label.FontWeight = now ? FontWeights.SemiBold : FontWeights.Normal;
        }

        // The agent at work, or the next thing to do.
        _working.Visibility = change.Busy ? Visibility.Visible : Visibility.Collapsed;
        _card.Visibility = change.Busy ? Visibility.Collapsed : Visibility.Visible;
        if (change.Busy && !_timelineRunning && _root.IsLoaded)
        {
            _timeline.Start(change.Rounds.Count > 0 && change.Rounds[^1].Request.Length > 0 ? change.Rounds[^1].Request : change.Title);
            _timelineRunning = true;
        }
        else if (!change.Busy && _timelineRunning)
        {
            _timeline.Stop();
            _timelineRunning = false;
        }
        if (!change.Busy) ShowCard(change);

        // Rounds: a row per round, built once; the last one's answer fills in when it comes.
        for (var i = 0; i < change.Rounds.Count; i++)
        {
            if (i == _answers.Count) AddRound(change.Rounds[i]);
            _answers[i].Text = change.Rounds[i].Answer ?? (i == change.Rounds.Count - 1 && change.Busy ? "Working on it…" : "No answer.");
        }
        _roundsHeading.Visibility = _rounds.Visibility = change.Rounds.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Which of the four steps the change is on.</summary>
    private static int Current(AppChange change) => change.Phase switch
    {
        AppChangePhase.Ready or AppChangePhase.Installing => 1,
        AppChangePhase.Checking => 2,
        AppChangePhase.Opening or AppChangePhase.Done => 3,
        AppChangePhase.Stopped when change.Rounds.Count > 0 && change.Rounds[^1].Pr => 3,
        _ => 0,
    };

    private void ShowCard(AppChange change)
    {
        var p = Theme.Current;
        _cardText.Foreground = Theme.B(p.Text2);
        _drop.Visibility = change.Open && change.Phase != AppChangePhase.Installing ? Visibility.Visible : Visibility.Collapsed;
        _askingWhatsWrong &= change.Phase == AppChangePhase.Checking;
        switch (change.Phase)
        {
            case AppChangePhase.Ready:
                Show(_heal ? "The fix is built" : "Your idea is built", change.Error is { } failed
                        ? "The last install failed: " + failed + "\nRestart builds it again."
                        : "Restart Crew to try it. Crew installs this build, starts again and opens this tab.",
                    ("", "Restart", () => _ = RestartAsync()), null, input: null);
                if (change.Error is not null) _cardText.Foreground = Theme.B(Theme.TextOn(p.Critical));
                break;
            case AppChangePhase.Installing:
                Show("Installing", "Crew builds it, closes and starts again on it. This takes a minute or two.", null, null, input: null);
                break;
            case AppChangePhase.Checking when _askingWhatsWrong:
                Show(_heal ? "What's still wrong?" : "What should change?", "Say what you see. The agent changes it, then Crew asks you to restart again.",
                    ("", "Send", () => Again(_input.Text)), ("", "Back", () => { _askingWhatsWrong = false; ShowCard(_change); }),
                    input: _heal ? "It still fails when…" : "It works, but…");
                break;
            case AppChangePhase.Checking:
                Show(_heal ? "Is it fixed?" : "Does it work?", "Crew is running the new build. Try it, then say.",
                    ("", _heal ? "Fixed" : "Works", () => AppChanges.Works(_id)),
                    ("", "Not yet", () => { _askingWhatsWrong = true; ShowCard(_change); }), input: null);
                break;
            case AppChangePhase.Stopped when change.Rounds.Count > 0 && change.Rounds[^1].Pr:
                Show("The pull request wasn't opened", change.Error ?? "The agent stopped.", ("", "Try again", () => AppChanges.Works(_id)), null, input: null);
                break;
            case AppChangePhase.Stopped:
                Show(change.Error == AppChangeRunner.StoppedByUser ? "Stopped" : "The agent stopped",
                    change.Error == AppChangeRunner.StoppedByUser ? "Try again when you're ready, with anything to do differently." : change.Error ?? "It couldn't finish.",
                    ("", "Try again", () => Again(_input.Text.Trim().Length > 0 ? _input.Text : "Carry on where you stopped.")), null,
                    input: "Optional: what to do differently");
                break;
            case AppChangePhase.Done:
                Show("Pull request opened", change.PrUrl ?? "", ("", "Open", () => _ = OpenPrAsync()), null, input: null);
                break;
            case AppChangePhase.Nothing:
                Show("Nothing to fix", "Crew's log shows nothing worth fixing right now. Nothing was changed.", null, null, input: null);
                break;
            case AppChangePhase.Dropped:
                Show("Dropped", $"No pull request was opened. The agent's commits stay on {change.Branch}.", null, null, input: null);
                break;
        }
    }

    /// <summary>Sets the card's title, text, the input (null hides it) and its two buttons (null hides one).</summary>
    private void Show(string title, string text, (string Glyph, string Label, Action Run)? primary, (string Glyph, string Label, Action Run)? secondary, string? input)
    {
        _cardTitle.Text = title;
        _cardText.Text = text;
        _input.Visibility = input is null ? Visibility.Collapsed : Visibility.Visible;
        _input.PlaceholderText = input ?? "";
        Set(_primary, primary, ref _onPrimary);
        Set(_secondary, secondary, ref _onSecondary);
        _primary.IsEnabled = !_askingWhatsWrong || _input.Text.Trim().Length > 0;
        if (input is not null && _root.IsLoaded) _input.Focus(FocusState.Programmatic);

        static void Set(Button b, (string Glyph, string Label, Action Run)? what, ref Action? run)
        {
            b.Visibility = what is null ? Visibility.Collapsed : Visibility.Visible;
            run = what?.Run;
            if (what is { } w) Relabel(b, w.Glyph, w.Label);
        }
    }

    private void AddRound(AppChangeRound round)
    {
        var p = Theme.Current;
        var who = new TextBlock
        {
            Text = round.Pr ? "PULL REQUEST" : _answers.Count == 0 ? (_heal ? "SELF HEAL" : "THE IDEA") : "ROUND " + (_answers.Count + 1),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 120,
            Foreground = Theme.B(p.Text3),
        };
        var ask = new TextBlock
        {
            Text = round.Request.Length > 0 ? round.Request : "Read Crew's log and fix what it shows.",
            FontSize = 13,
            Foreground = Theme.B(p.Text2),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        };
        var answer = new TextBlock { FontSize = 14, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        _rounds.Children.Add(Card(new StackPanel { Spacing = 6, Children = { who, ask, answer } }));
        _answers.Add(answer);
    }

    private void Again(string request)
    {
        if (request.Trim().Length == 0) return;
        _input.Text = "";
        _askingWhatsWrong = false;
        AppChanges.Again(_id, request);
    }

    /// <summary>Restart: asks first while terminals run (restarting ends them), then starts the install.</summary>
    private async Task RestartAsync()
    {
        if (Terminals.RunningCount is var n and > 0)
        {
            var them = n == 1 ? "1 terminal is" : $"{n} terminals are";
            if (!await ConfirmAsync(_root.XamlRoot, "Restart Crew?", $"{them} still running. Restarting ends {(n == 1 ? "it" : "them")}.", "Restart", "Later"))
                return;
        }
        if (AppChanges.Restart(_id) is { } why) Toast(_root, why, error: true);
    }

    private async Task DropAsync()
    {
        if (!await ConfirmAsync(_root.XamlRoot, "Drop this?", $"The agent stops and no pull request is opened. Its commits stay on {_change.Branch}.", "Drop", "Keep"))
            return;
        AppChanges.Drop(_id);
    }

    private async Task OpenPrAsync()
    {
        if (_change.PrUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri)) await OpenLinkAsync(uri);
    }

    private static FrameworkElement Gap(FrameworkElement e, double top)
    {
        e.Margin = new Thickness(e.Margin.Left, top, e.Margin.Right, e.Margin.Bottom);
        return e;
    }
}
