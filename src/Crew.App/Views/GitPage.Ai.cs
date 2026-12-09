using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's assistant (the right column): a conversation about this repo, with what's on screen as its context
/// (<see cref="GitAssist"/>), and the repo's own suggestions under it, each a click away (pull, pull all, push, PR).
/// </summary>
internal sealed partial class GitPage
{
    private readonly AgentConversation _chat = new("Ask about this repo: why a pull was skipped, what a commit does, how to untangle a conflict.");
    private readonly AgentBar _ask = new("Ask about this repo…");
    private readonly List<ChatTurn> _turns = [];
    private readonly StackPanel _suggestions = new() { Spacing = 6 };
    private readonly Dictionary<string, Button> _suggestionButtons = [];
    private readonly TextBlock _askWhere = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private string? _commitDiffForAi;
    private bool _asking;

    // Ask Claude folds to a strip on the right edge (kept between runs).
    private readonly ColumnDefinition _aiColumn = new();
    private Grid _aiPanel = null!;
    private Border _aiStrip = null!;
    private ResizeGrip? _aiGrip;
    private bool _aiFolded, _aiWide;
    private Grid _aiHolder = null!;
    private Grid _middle = null!;
    private readonly FontIcon _wideIcon = new() { Glyph = "\uE72B", FontSize = 14 }; // ← grows left; → back

    private Grid AssistantColumn()
    {
        var p = P;
        _askWhere.Foreground = Theme.B(p.Text3);
        var head = new Grid { ColumnSpacing = 8, Padding = new Thickness(16, 12, 16, 12), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 0, 1) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var bolt = new Viewbox { Width = 15, Height = 15, VerticalAlignment = VerticalAlignment.Center, Child = ClaudeIcon() };
        var title = new TextBlock { Text = "Ask Claude", FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _askWhere.HorizontalAlignment = HorizontalAlignment.Right;
        var fold = IconButton("\uE76C", "Fold Ask Claude");
        fold.Margin = new Thickness(0, -6, -8, -6);
        fold.Click += (_, _) => { FoldAssistant(true); AiFolded.Save(1); };
        // Beside the name: expand over the middle (the graph and commit step aside), or back.
        var wide = IconButton(_wideIcon, "Expand Ask Claude");
        wide.Margin = new Thickness(-4, -6, 0, -6);
        wide.Click += (_, _) => WidenAssistant(!_aiWide);
        Grid.SetColumn(title, 1);
        Grid.SetColumn(wide, 2);
        Grid.SetColumn(_askWhere, 3);
        Grid.SetColumn(fold, 4);
        head.Children.Add(bolt);
        head.Children.Add(title);
        head.Children.Add(wide);
        head.Children.Add(_askWhere);
        head.Children.Add(fold);
        _chat.Root.Padding = new Thickness(14, 8, 14, 0);
        var suggested = new StackPanel { Spacing = 6, Padding = new Thickness(16, 4, 16, 4), Children = { DescriptionView.Caps("Suggested", p.Text3), _suggestions } };
        _ask.Root.Margin = new Thickness(10, 6, 10, 12);
        _ask.Root.MaxWidth = double.PositiveInfinity;
        _ask.Send += () => Ask(_ask.Request());
        var panel = new Grid { Background = Theme.B(p.Card), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Margin = new Thickness(8, 12, 12, 12) };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_chat.Root, 1);
        Grid.SetRow(suggested, 2);
        Grid.SetRow(_ask.Root, 3);
        panel.Children.Add(head);
        panel.Children.Add(_chat.Root);
        panel.Children.Add(suggested);
        panel.Children.Add(_ask.Root);
        _suggestions.Tag = suggested;
        _aiPanel = panel;

        // Folded: a strip with the panel's mark; a click opens it again.
        var open = IconButton(new Viewbox { Width = 16, Height = 16, Child = ClaudeIcon() }, "Open Ask Claude");
        open.Click += (_, _) => { FoldAssistant(false); AiFolded.Save(0); };
        var openArrow = IconButton("\uE76B", "Open Ask Claude");
        openArrow.Click += (_, _) => { FoldAssistant(false); AiFolded.Save(0); };
        _aiStrip = new Border
        {
            Width = 44,
            Margin = new Thickness(0, 12, 12, 12),
            Padding = new Thickness(0, 8, 0, 8),
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Visibility = Visibility.Collapsed,
            Child = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, Children = { openArrow, open } },
        };
        return new Grid { Children = { panel, _aiStrip } };
    }

    /// <summary>Folds Ask Claude to its strip (the middle takes the room) or opens it at its kept width.</summary>
    private void FoldAssistant(bool fold)
    {
        if (fold && _aiWide) WidenAssistant(false);
        _aiFolded = fold;
        _aiPanel.Visibility = fold ? Visibility.Collapsed : Visibility.Visible;
        _aiStrip.Visibility = fold ? Visibility.Visible : Visibility.Collapsed;
        if (_aiGrip is not null) _aiGrip.Visibility = _aiPanel.Visibility;
        _aiColumn.Width = fold ? GridLength.Auto : ResizeGrip.ColumnWidth(AiWidth, 390, 280, 760);
    }

    /// <summary>Ask Claude across the middle too (the branch's graph and commit step aside), or back beside them.</summary>
    private void WidenAssistant(bool wide)
    {
        _aiWide = wide;
        _middle.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(_aiHolder, wide ? 1 : 2);
        Grid.SetColumnSpan(_aiHolder, wide ? 2 : 1);
        if (_aiGrip is not null) _aiGrip.Visibility = wide || _aiFolded ? Visibility.Collapsed : Visibility.Visible;
        _wideIcon.Glyph = wide ? "\uE72A" : "\uE72B";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName((UIElement)_wideIcon.Parent ?? _wideIcon, wide ? "Back beside the graph" : "Expand Ask Claude");
    }

    /// <summary>The header's "repo · branch": the branch Claude is looking at (the one picked, else the one checked out).</summary>
    private void ShowAskWhere() =>
        _askWhere.Text = _repo.Length == 0 ? "" : (_selBranch ?? _current) is { Length: > 0 } b ? $"{Name(_repo)} · {b}" : Name(_repo);

    private void ResetAssistant()
    {
        _turns.Clear();
        _chat.Show(_turns);
        ShowAskWhere();
    }

    /// <summary>What the assistant sees: the repo's state and what's picked on screen.</summary>
    private GitState State() => new(Name(_repo), _current, _dirty, _branches, _stashes, _lastPullAll, _selBranch, _selCommit,
        _selCommit is null ? null : _commitFiles, _commitDiffForAi);

    /// <summary>Asks the assistant (a toast's Ask AI, a suggestion, Explain, or the box).</summary>
    private async void Ask(string question)
    {
        question = question.Trim();
        if (question.Length == 0 || _asking || _repo.Length == 0) return;
        if (_aiFolded) { FoldAssistant(false); AiFolded.Save(0); }
        _asking = true;
        var history = _turns.Select(t => (t.Role == ChatTurn.User, t.Text)).ToList();
        _turns.Add(new ChatTurn(ChatTurn.User, question, DateTimeOffset.Now));
        _chat.Show(_turns, thinking: true);
        _ask.Clear();
        try
        {
            if (_selCommit is { } c && _commitDiffForAi is null) _commitDiffForAi = await CommitDiffAsync(c);
            var state = State();
            var (answer, by, error) = await Task.Run(() => GitAssist.AskAsync(_host.Relay, state, history, question, _host.Settings, CancellationToken.None, _host.Health));
            _turns.Add(answer is not null ? new ChatTurn(ChatTurn.Claude, answer, DateTimeOffset.Now, By: by) : new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: error ?? "No answer."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git ask", ex);
            _turns.Add(new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: First(ex.Message)));
        }
        finally
        {
            _asking = false;
            _chat.Show(_turns);
        }
    }

    /// <summary>The picked commit's diff for the assistant, file by file, up to <see cref="GitAssist.MaxDiff"/>.</summary>
    private async Task<string> CommitDiffAsync(LogCommit c)
    {
        var text = new System.Text.StringBuilder();
        foreach (var f in _commitFiles)
        {
            if (text.Length > GitAssist.MaxDiff) break;
            try
            {
                var unified = await new ProcessGitRunner().RunAsync(_repo, ["diff-tree", "-p", "-M", "--root", "-m", "--first-parent", "--unified=3", "--no-commit-id", c.Hash, "--", f.Path], CancellationToken.None);
                text.AppendLine(unified);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { text.AppendLine($"({f.Path}: {First(ex.Message)})"); }
        }
        return text.ToString();
    }

    /// <summary>The repo's suggestions as buttons, kept by their text; a click runs it.</summary>
    private void ShowSuggestions()
    {
        var list = GitAssist.Suggestions(State(), MainBranch(), DateTimeOffset.Now);
        var texts = list.Select(s => s.Text).ToHashSet();
        foreach (var gone in _suggestionButtons.Keys.Where(k => !texts.Contains(k)).ToList())
        {
            _suggestions.Children.Remove(_suggestionButtons[gone]);
            _suggestionButtons.Remove(gone);
        }
        for (var i = 0; i < list.Count; i++)
        {
            var s = list[i];
            if (!_suggestionButtons.TryGetValue(s.Text, out var button))
            {
                button = CrewButton(ClaudeIcon(), s.Text, text: true);
                button.HorizontalAlignment = HorizontalAlignment.Left;
                // A suggestion reads as a sentence, not a button label in capitals.
                if (button.Content is StackPanel { Children: [_, TextBlock label] }) { label.Text = s.Text; label.CharacterSpacing = 0; label.FontWeight = FontWeights.Normal; }
                button.Click += async (_, _) => await RunSuggestionAsync(s);
                _suggestionButtons[s.Text] = button;
            }
            if (_suggestions.Children.IndexOf(button) != i)
            {
                _suggestions.Children.Remove(button);
                _suggestions.Children.Insert(i, button);
            }
        }
        ((FrameworkElement)_suggestions.Tag).Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RunSuggestionAsync(GitSuggestion s)
    {
        switch (s.Kind)
        {
            case GitSuggestionKind.Pull: await PullAsync(); break;
            case GitSuggestionKind.PullAll: await PullAllAsync(); break;
            case GitSuggestionKind.Push: await PushAsync(); break;
            case GitSuggestionKind.CreatePr: CreatePr(_createPr.Visibility == Visibility.Visible ? _createPr : _root, _current); break;
            case GitSuggestionKind.Stashes: _tabs.Select(1); ShowLeft(); break;
            case GitSuggestionKind.Ask: Ask(s.Text); break;
        }
    }
}
