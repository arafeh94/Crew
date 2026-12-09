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

    private Grid AssistantColumn()
    {
        var p = P;
        _askWhere.Foreground = Theme.B(p.Text3);
        var head = new Grid { ColumnSpacing = 8, Padding = new Thickness(16, 12, 16, 12), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(0, 0, 0, 1) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var bolt = new FontIcon { Glyph = "\uE945", FontSize = 14, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = "Ask AI", FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _askWhere.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(title, 1);
        Grid.SetColumn(_askWhere, 2);
        head.Children.Add(bolt);
        head.Children.Add(title);
        head.Children.Add(_askWhere);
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
        return panel;
    }

    private void ResetAssistant()
    {
        _turns.Clear();
        _chat.Show(_turns);
        _askWhere.Text = _repo.Length > 0 ? Name(_repo) : "";
    }

    /// <summary>What the assistant sees: the repo's state and what's picked on screen.</summary>
    private GitState State() => new(Name(_repo), _current, _dirty, _branches, _stashes, _lastPullAll, _selBranch, _selCommit,
        _selCommit is null ? null : _commitFiles, _commitDiffForAi);

    /// <summary>Asks the assistant (a toast's Ask AI, a suggestion, Explain, or the box).</summary>
    private async void Ask(string question)
    {
        question = question.Trim();
        if (question.Length == 0 || _asking || _repo.Length == 0) return;
        _asking = true;
        var history = _turns.Select(t => (t.Role == ChatTurn.User, t.Text)).ToList();
        _turns.Add(new ChatTurn(ChatTurn.User, question, DateTimeOffset.Now));
        _chat.Show(_turns, thinking: true);
        _ask.Clear();
        try
        {
            if (_selCommit is { } c && _commitDiffForAi is null) _commitDiffForAi = await CommitDiffAsync(c);
            var state = State();
            var (answer, error) = await Task.Run(() => GitAssist.AskAsync(_host.Relay, state, history, question, _host.Settings, CancellationToken.None, _host.Health));
            _turns.Add(answer is not null ? new ChatTurn(ChatTurn.Claude, answer, DateTimeOffset.Now) : new ChatTurn(ChatTurn.Claude, "", DateTimeOffset.Now, Error: error ?? "No answer."));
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
                button = CrewButton("\uE945", s.Text, text: true);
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
