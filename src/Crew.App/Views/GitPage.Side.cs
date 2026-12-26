using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// "/btw …" in Ask Claude (<see cref="GitSide"/>): a question on the side, its answer in a card over the box while the
/// thread goes on. One card a thread, until its × or the next one; nothing of it goes into the conversation.
/// </summary>
internal sealed partial class GitPage
{
    private sealed record Aside(string Question, CancellationTokenSource Stop)
    {
        public string? Answer { get; set; }
        public string? Error { get; set; }
    }

    private readonly Dictionary<string, Aside> _asides = [];
    private readonly Border _aside = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(10, 0, 10, 0) };
    private readonly TextBlock _asideQuestion = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _asideAnswer = new() { Padding = new Thickness(0, 0, 8, 4) };
    /// <summary>What the card shows: the same one again draws nothing.</summary>
    private (Aside? Of, bool Done) _asideShown;

    private Border SideAnswer()
    {
        var p = P;
        _asideQuestion.Foreground = Theme.B(p.Text3);
        var head = new Grid { ColumnSpacing = 10 };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) head.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        var close = IconButton(new FontIcon { Glyph = "\uE711", FontSize = 11 }, "Close");
        close.Width = close.Height = 28;
        close.Click += (_, _) =>
        {
            if (_asides.Remove(ChatRepo + "|" + _threadId, out var gone)) gone.Stop.Cancel();
            ShowSideAnswer();
        };
        Grid.SetColumn(_asideQuestion, 1);
        Grid.SetColumn(close, 2);
        head.Children.Add(new TextBlock { Text = "By the way", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(_asideQuestion);
        head.Children.Add(close);
        _aside.Background = Theme.B(p.Card2);
        _aside.BorderBrush = Theme.B(p.Border);
        _aside.BorderThickness = new Thickness(1);
        _aside.CornerRadius = new CornerRadius(10);
        _aside.Padding = new Thickness(14, 6, 6, 8);
        _aside.Child = new StackPanel { Spacing = 4, Children = { head, new ScrollViewer { MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _asideAnswer } } };
        return _aside;
    }

    /// <summary>Asks it now, whatever the thread is doing. Without a question, the box waits for one.</summary>
    private async void AskAside(string question)
    {
        if (question.Length == 0)
        {
            _ask.Input.Text = "/btw ";
            _ask.Input.SelectionStart = _ask.Input.Text.Length;
            _ask.Focus();
            return;
        }
        if (_repo.Length == 0 || Thread(_threadId) is not { } thread) return;
        _ask.Clear();
        var (repo, id) = (ChatRepo, thread.Id);
        var key = repo + "|" + id;
        if (_asides.Remove(key, out var before)) before.Stop.Cancel();
        var aside = _asides[key] = new Aside(question, new CancellationTokenSource());
        ShowSideAnswer();
        try
        {
            var session = _asks.TryGetValue(id, out var run) && run.Session is { } live ? live : thread.Session;
            var history = thread.Turns.Select(t => (Mine: t.Role == Crew.Core.Widgets.ChatTurn.User, Text: ForClaude(t))).Where(t => t.Text.Length > 0).ToList();
            var steps = (_steps.GetValueOrDefault(id) ?? NoSteps).Select(s => s.Title).Concat(run?.Agents.All.Where(a => a.IsRunning).Select(a => "An agent: " + a.Title) ?? []).ToList();
            var model = GitAssist.Model(_host.Settings);
            (aside.Answer, aside.Error) = await Task.Run(() => GitSide.AskAsync(_host.Relay, question, session, model, history, steps, repo, aside.Stop.Token));
        }
        catch (OperationCanceledException) when (aside.Stop.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            Log.Error("git ask btw", ex);
            aside.Error = First(ex.Message);
        }
        ShowSideAnswer();
    }

    /// <summary>The card of the thread on screen.</summary>
    private void ShowSideAnswer()
    {
        var aside = _repo.Length == 0 ? null : _asides.GetValueOrDefault(ChatRepo + "|" + _threadId);
        _aside.Visibility = aside is null ? Visibility.Collapsed : Visibility.Visible;
        var shown = (aside, aside is { Answer: not null } or { Error: not null });
        if (shown == _asideShown) return;
        _asideShown = shown;
        if (aside is null) { _asideAnswer.Child = null; return; }
        _asideQuestion.Text = aside.Question.ReplaceLineEndings(" ");
        _asideAnswer.Child = aside.Answer is { } answer ? RichText.Render(answer, [], [], whole: true)
            : aside.Error is { } why ? new TextBlock { Text = "Couldn't answer: " + why, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(P.CriticalText) }
            : SkeletonLines(2);
    }
}
