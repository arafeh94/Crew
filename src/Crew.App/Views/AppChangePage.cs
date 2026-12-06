using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.AppChanges;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A Self heal or Idea! tab, built like a widget's (<see cref="WidgetPage"/>): the steps on top (Heal or Build,
/// Restart, Check or Try it, Pull request), the agent's steps and Stop over the page while a round runs
/// (<see cref="AgentOverlay"/>), and once it is done, what the agent said with the bar at the bottom
/// (<see cref="AgentBar"/>): a box to ask for more (pasted screenshots and files attach) and the step's buttons
/// (Restart, Fixed or Works, Try again, Open, Drop). Each element is built once and changed in place as the change
/// moves on; a new round adds only its own row. The rounds run in <see cref="AppChanges"/>, so closing the tab doesn't
/// stop them.
/// </summary>
internal sealed class AppChangePage
{
    private readonly string _id;
    private readonly bool _heal;
    private readonly Grid _root = new() { Background = Theme.B(Theme.Current.Page) };
    private readonly StepsBar _steps;
    private readonly AgentOverlay _overlay;

    private readonly TextBlock _status, _statusText;
    private readonly ScrollViewer _content;
    private readonly AgentBar _bar;
    private readonly Button _primary = CrewButton("", "Restart", primary: true);
    private readonly Button _drop = CrewButton("", "Drop");
    private Action? _onPrimary;
    private Action? _onSend; // Enter in the bar's box, when this step takes a request

    private readonly StackPanel _rounds = new() { Spacing = 10 };
    private readonly List<TextBlock> _answers = [];

    private AppChange _change;

    public UIElement Root => _root;

    public AppChangePage(AppChange change)
    {
        _id = change.Id;
        _change = change;
        _heal = change.Kind == AppChangeKind.Heal;
        var p = Theme.Current;

        _steps = _heal ? new StepsBar("Heal", "Restart", "Check", "Pull request") : new StepsBar("Build", "Restart", "Try it", "Pull request");
        _overlay = new AgentOverlay(_heal ? "Agent Healing" : "Agent Building");
        _overlay.Stop += () => { _overlay.Stopping(); AppChanges.StopRound(_id); };

        // Where the change is, and what the agent said in each round. Room at the bottom for the bar.
        _status = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap };
        _statusText = new TextBlock { FontSize = 14, Foreground = Theme.B(p.Text2), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var column = new StackPanel
        {
            MaxWidth = 760,
            Padding = new Thickness(24, 24, 24, 160),
            Spacing = 0,
            Children = { _status, Gap(_statusText, 8), Gap(_rounds, 28) },
        };
        var content = _content = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = column };

        _bar = new AgentBar("", _primary, _drop);
        _bar.Send += () => _onSend?.Invoke();
        _primary.Click += (_, _) => _onPrimary?.Invoke();
        _drop.Click += async (_, _) => await DropAsync();

        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(_steps.Root);
        foreach (var layer in new FrameworkElement[] { content, _bar.Root, _overlay.Root })
        {
            Grid.SetRow(layer, 1);
            _root.Children.Add(layer);
        }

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
            _overlay.StopTimeline();
        };
        Apply(change);
    }

    private void OnChanged(AppChange change)
    {
        if (change.Id != _id) return;
        var before = _change;
        Apply(change);
        // A round's end or a failed install: said once, as a toast (the page shows what to do next).
        if (change.Phase == before.Phase && change.Error == before.Error) return;
        if (change.Phase == AppChangePhase.Ready && before.Busy) Toast(_root, "Built. Restart Crew to try it.");
        else if (change.Phase == AppChangePhase.Ready && change.Error is { } failed) Toast(_root, "The new Crew didn't install: " + failed, error: true);
        else if (change.Phase == AppChangePhase.Done) Toast(_root, "Pull request opened.");
        else if (change.Phase == AppChangePhase.Stopped && change.Error == AppChangeRunner.StoppedByUser) Toast(_root, "Stopped.");
        else if (change.Phase == AppChangePhase.Stopped) Toast(_root, "The agent stopped: " + change.Error, error: true);
    }

    private void OnStep(string id, AgentStep step)
    {
        if (id == _id) _overlay.Push(step);
    }

    /// <summary>Shows the change as it is now: changes the kept elements in place, and adds rows only for new rounds.</summary>
    private void Apply(AppChange change)
    {
        _change = change;

        // Steps: done ones checked, the current one lit; none for a change that ended without finishing.
        if (change.Phase is AppChangePhase.Nothing or AppChangePhase.Dropped) _steps.Set(-1);
        else _steps.Set(Current(change), allDone: change.Phase == AppChangePhase.Done);

        // The agent at work covers the page, as on a widget's tab; what is under it hides, so it doesn't show through.
        _content.Visibility = change.Busy ? Visibility.Collapsed : Visibility.Visible;
        if (change.Busy && !_overlay.Working && _root.IsLoaded) _overlay.ShowWorking(Asked(change));
        else if (!change.Busy) _overlay.Hide();
        Next(change);

        // Rounds: a row per round, built once; the last one's answer fills in when it comes.
        for (var i = 0; i < change.Rounds.Count; i++)
        {
            if (i == _answers.Count) AddRound(change.Rounds[i]);
            _answers[i].Text = change.Rounds[i].Answer ?? (i == change.Rounds.Count - 1 && change.Busy ? "Working on it…" : "No answer.");
        }
    }

    /// <summary>The line the agent's steps show under their heading: what the last round asked.</summary>
    private string Asked(AppChange change)
    {
        var request = change.Rounds.Count > 0 ? change.Rounds[^1].Request : change.Request;
        var (words, files) = AttachedFiles.Split(request);
        var line = words.Trim().Split('\n')[0].Trim();
        if (line.Length > 0) return line;
        if (files.Count > 0) return files.Count == 1 ? "1 attached file" : $"{files.Count} attached files";
        return _heal ? "Reading Crew's log" : "Building the idea";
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

    /// <summary>What the page says now, and the bar for the next step: its box (or none) and its button.</summary>
    private void Next(AppChange change)
    {
        var p = Theme.Current;
        _statusText.Foreground = Theme.B(p.Text2);
        var ask = (Action)(() => Again(_bar.Request()));
        switch (change.Phase)
        {
            case AppChangePhase.Working or AppChangePhase.Opening:
                Say(_heal ? "Healing" : "Building", "The agent is at work.", null, null, null);
                break;
            case AppChangePhase.Ready:
                Say(_heal ? "The fix is built" : "Your idea is built", change.Error is { } failed
                        ? "The last install failed: " + failed + "\nRestart builds it again."
                        : "Restart Crew to try it: Crew installs this build, starts again and opens this tab.",
                    "Ask for a change", ask, ("", "Restart", () => _ = RestartAsync()));
                if (change.Error is not null) _statusText.Foreground = Theme.B(Theme.TextOn(p.Critical));
                break;
            case AppChangePhase.Installing:
                Say("Installing", "Crew builds it, closes and starts again on it. This takes a minute or two.", null, null, null);
                break;
            case AppChangePhase.Checking:
                Say(_heal ? "Is it fixed?" : "Does it work?", "Crew is running the new build. Try it. Still wrong? Say what below.",
                    _heal ? "What's still wrong?" : "What should change?", ask, ("", _heal ? "Fixed" : "Works", () => AppChanges.Works(_id)));
                break;
            case AppChangePhase.Stopped when change.Rounds.Count > 0 && change.Rounds[^1].Pr:
                Say("The pull request wasn't opened", change.Error ?? "The agent stopped.", null, null, ("", "Try again", () => AppChanges.Works(_id)));
                break;
            case AppChangePhase.Stopped:
                var byYou = change.Error == AppChangeRunner.StoppedByUser;
                Say(byYou ? "Stopped" : "The agent stopped", byYou ? "Try again when you're ready, with anything to do differently." : change.Error ?? "It couldn't finish.",
                    "Optional: what to do differently", ask,
                    ("", "Try again", () => { var r = _bar.Request(); Again(r.Length > 0 ? r : "Carry on where you stopped."); }));
                break;
            case AppChangePhase.Done:
                Say("Pull request opened", change.PrUrl ?? "", null, null, ("", "Open", () => _ = OpenPrAsync()));
                break;
            case AppChangePhase.Nothing:
                Say("Nothing to fix", "Crew's log shows nothing worth fixing right now. Nothing was changed.", null, null, null);
                break;
            case AppChangePhase.Dropped:
                Say("Dropped", $"No pull request was opened. The agent's commits stay on {change.Branch}.", null, null, null);
                break;
        }
        _drop.Visibility = change.Open && change.Phase is not (AppChangePhase.Installing or AppChangePhase.Working or AppChangePhase.Opening)
            ? Visibility.Visible : Visibility.Collapsed;
        _bar.Root.Visibility = !change.Busy && (_primary.Visibility == Visibility.Visible || _drop.Visibility == Visibility.Visible)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Sets the status, the bar's box (a hint and what Enter does; null hides it) and its main button (null hides it).</summary>
    private void Say(string status, string text, string? box, Action? send, (string Glyph, string Label, Action Run)? button)
    {
        _status.Text = status;
        _statusText.Text = text;
        _bar.ShowInput(box);
        _onSend = send;
        _primary.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        _onPrimary = button?.Run;
        if (button is { } b) Relabel(_primary, b.Glyph, b.Label);
        if (box is not null && _root.IsLoaded) _bar.Focus();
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
        // What was asked, in the user's words; the attached files by name (the agent got their paths).
        var (words, files) = AttachedFiles.Split(round.Request);
        var ask = new TextBlock
        {
            Text = words.Length > 0 ? words : files.Count > 0 ? "" : "Read Crew's log and fix what it shows.",
            FontSize = 13,
            Foreground = Theme.B(p.Text2),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Visibility = words.Length > 0 || files.Count == 0 ? Visibility.Visible : Visibility.Collapsed,
        };
        var card = new StackPanel { Spacing = 6, Children = { who, ask } };
        if (files.Count > 0)
            card.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = "\uE723", FontSize = 12, Foreground = Theme.B(p.Text3) },
                    new TextBlock { Text = string.Join(", ", files), FontSize = 12, Foreground = Theme.B(p.Text3), TextTrimming = TextTrimming.CharacterEllipsis },
                },
            });
        var answer = new TextBlock { FontSize = 14, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        card.Children.Add(answer);
        _rounds.Children.Add(Card(card));
        _answers.Add(answer);
    }

    private void Again(string request)
    {
        if (request.Trim().Length == 0) return;
        _bar.Clear();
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
