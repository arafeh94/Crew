using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Home's search and its sections. The search box finds issues of every status and person (<see cref="BoardSearch"/>):
/// its results show in place of the board, which stays as drawn behind them, so clearing the box brings it back at once.
/// Pinned and Watching (<see cref="BoardWatches"/>) are the board's first cards; a click on their header folds them.
/// </summary>
public sealed partial class MainWindow
{
    // ---- Rows shown a second time ---------------------------------------------------------------------------------

    // An element has one place, and the board has the issue's own row: Watching and the search results keep rows of theirs.
    private readonly Dictionary<string, FrameworkElement> _watchRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FrameworkElement> _findRows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The issues' rows in one of those places: kept ones with their texts changed in place, and up to a batch of new
    /// ones. With <paramref name="more"/>, the rest are held by skeletons: draw again for the next batch.
    /// </summary>
    private List<UIElement> CopyRows(Dictionary<string, FrameworkElement> kept, IReadOnlyList<TaskRow> rows, out bool more)
    {
        more = false;
        var built = 0;
        var views = new List<UIElement>(rows.Count);
        foreach (var t in rows)
        {
            if (kept.TryGetValue(t.Key, out var view)) UpdateRow((RowParts)view.Tag, t);
            else if (built < RowsPerBatch)
            {
                built++;
                kept[t.Key] = view = (FrameworkElement)TaskView(t, copy: true);
            }
            else
            {
                more = true;
                view = Bone(double.NaN, _rowHeight, 6);
                view.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
            views.Add(view);
        }
        if (kept.Count > 2 * rows.Count + 100)
        {
            var shown = rows.Select(t => t.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var gone in kept.Keys.Where(k => !shown.Contains(k)).ToList()) kept.Remove(gone);
        }
        return views;
    }

    /// <summary>The issue as any part of Home holds it (board, Watching, search results, AI results, pins).</summary>
    private JiraIssue? CopyOf(string key)
    {
        if (_drawnIssues.TryGetValue(key, out var drawn)) return drawn;
        return Watched(key) ?? _findSeen.GetValueOrDefault(key) ?? _aiSearch?.Issues?.FirstOrDefault(Is) ?? _pinnedHeld.GetValueOrDefault(key);
        bool Is(JiraIssue i) => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether Watching or the search results show the issue: those read its changes by key, as the pins do.</summary>
    private bool IsCopied(string key) => _findSeen.ContainsKey(key) || Watched(key) is not null;

    /// <summary>Jira's newer copy of an issue, for Watching and the search results. (An edit made here shows through <see cref="_edits"/>.)</summary>
    private void PatchCopies(IssuePatch p)
    {
        if (p.Updated is null) return;
        if (Watched(p.Key) is not null) _watched = Patched(_watched!);
        if (!_findSeen.TryGetValue(p.Key, out var seen)) return;
        _findSeen[p.Key] = p.ApplyTo(seen);
        _findJira = Patched(_findJira);

        IReadOnlyList<JiraIssue> Patched(IReadOnlyList<JiraIssue> list) =>
            list.Select(i => i.Key.Equals(p.Key, StringComparison.OrdinalIgnoreCase) ? p.ApplyTo(i) : i).ToList();
    }

    /// <summary>The issue changed: Watching and the search results take it in their kept rows.</summary>
    private void ShowCopies(string key)
    {
        if (Watched(key) is not null) PlaceBoardSoon();
        if (_findText.Length > 0 && _findRows.ContainsKey(key)) (_findHold ??= new RedrawHold(Content)).Run(RenderFound);
    }

    // ---- Search ---------------------------------------------------------------------------------------------------

    /// <summary>Wait this long after the typing pause before asking Jira: what Crew holds shows at once meanwhile.</summary>
    private static readonly TimeSpan AskJiraAfter = TimeSpan.FromMilliseconds(250);

    private readonly StackPanel _foundPanel = new() { Visibility = Visibility.Collapsed };
    private string _findText = "";                       // what the results are for; "" shows the board
    private int _findRun;                                // a newer search drops an older one's answer
    private bool _findBusy;                              // Jira hasn't answered yet
    private string? _findError;
    private IReadOnlyList<JiraIssue> _findJira = [];      // Jira's answer
    private readonly Dictionary<string, JiraIssue> _findSeen = new(StringComparer.OrdinalIgnoreCase); // every answer since the box was empty: the next letter filters these at once
    private IReadOnlyList<JiraIssue> _boardShows = [];    // what the board itself shows, told to widgets again when the search is cleared
    private RedrawHold? _findHold;
    private BoardCard? _findCard;
    private UIElement? _findBones, _findNone;
    private TextBlock? _findFailed;

    /// <summary>Shows the issues matching the text in place of the board; empty shows the board again.</summary>
    private void Find(string text)
    {
        if (text == _findText) { RenderFound(); return; }
        _findText = text;
        _findRun++;
        _findJira = [];
        _findError = null;
        _findBusy = text.Length > 0;
        ShowFoundOrBoard();
        if (text.Length == 0)
        {
            _findSeen.Clear();
            BoardShown(_boardShows);
            return;
        }
        using (UiWatch.Doing("home search")) RenderFound();
        _ = AskJiraAsync(text, _findRun);
    }

    /// <summary>The results while the box has text (an AI search shows its own), else the board.</summary>
    private void ShowFoundOrBoard()
    {
        var found = _findText.Length > 0 && _aiSearch is null;
        _foundPanel.Visibility = found ? Visibility.Visible : Visibility.Collapsed;
        _members.Visibility = found ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task AskJiraAsync(string text, int run)
    {
        await Task.Delay(AskJiraAfter);
        if (run != _findRun) return;
        IReadOnlyList<JiraIssue> found = [];
        string? error = null;
        try
        {
            var projects = _host.Settings.ProjectKeys.ToList();
            var names = await FindNamesAsync();
            if (run != _findRun) return;
            // Off the UI thread: reading the issues (descriptions included) is the slow part.
            if (BoardSearch.Jql(text, projects, names) is { } jql)
                found = await Task.Run(() => _host.Jira.SearchAsync(jql, CancellationToken.None, max: BoardSearch.Max));
        }
        catch (Exception ex)
        {
            Log.Write("home search: " + ex.Message);
            error = "Couldn't search Jira: " + ex.Message;
        }
        if (run != _findRun) return;
        _findBusy = false;
        _findError = error;
        _findJira = found;
        foreach (var i in found) _findSeen[i.Key] = i;
        (_findHold ??= new RedrawHold(Content)).Run(RenderFound);
    }

    /// <summary>The statuses, types, priorities and people a word can name. A list that can't be read is left out: titles are still searched.</summary>
    private async Task<BoardSearch.Names> FindNamesAsync()
    {
        IReadOnlyList<string> statuses = [], priorities = [];
        try { statuses = (await _host.StatusesAsync(CancellationToken.None)).Select(x => x.Name).ToList(); }
        catch (Exception ex) { Log.Write("home search, statuses: " + ex.Message); }
        try { priorities = await _host.PrioritiesAsync(CancellationToken.None); }
        catch (Exception ex) { Log.Write("home search, priorities: " + ex.Message); }
        // People by the name their rows show (Teams) and by their Jira name.
        var people = _host.Settings.Team.SelectMany(m => new[] { (m.AccountId, PeopleNames.Of(m)), (m.AccountId, m.DisplayName) }).ToList();
        return new BoardSearch.Names(statuses, BoardFilter.Types(HeldIssues(), null), priorities, people);
    }

    /// <summary>Every issue Home holds now, each once: these are searched without asking Jira.</summary>
    private IEnumerable<JiraIssue> HeldIssues() =>
        _findSeen.Values.Concat(_drawnIssues.Values).Concat(_watched ?? []).Concat(_pinnedHeld.Values).DistinctBy(i => i.Key, StringComparer.OrdinalIgnoreCase);

    private void RenderFound()
    {
        if (_findText.Length == 0) return;
        var now = DateTimeOffset.UtcNow;
        var held = BoardFilter.BySearch(BoardFilter.WithEdits(HeldIssues().ToList(), _edits, now), _findText);
        var found = BoardSearch.Merge(BoardFilter.WithEdits(_findJira, _edits, now), held);
        if (_findCard is not { } c)
        {
            c = _findCard = NewCard();
            // Says why issues the filters hide are here.
            var note = Text("All statuses and people", "CaptionTextBlockStyle", Theme.B(Theme.Current.Text3));
            note.VerticalAlignment = VerticalAlignment.Center;
            c.Head.Children.Remove(c.Title);
            c.Head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { c.Title, note } });
            _foundPanel.Children.Add(c.Card);
        }
        SetText(c.Title, _findJira.Count >= BoardSearch.Max ? $"First {found.Count} results" : "Results");
        SetText(c.Count, found.Count.ToString(System.Globalization.CultureInfo.CurrentCulture));
        var want = new List<UIElement> { c.Head };
        if (_findError is { } error)
        {
            _findFailed ??= Text("", "CaptionTextBlockStyle", Theme.B(Theme.Current.Critical));
            _findFailed.TextWrapping = TextWrapping.Wrap;
            SetText(_findFailed, error);
            want.Add(_findFailed);
        }
        want.AddRange(CopyRows(_findRows, BoardView.Rows(found, _host.Settings, now, PeopleNames.Of), out var more));
        if (_findBusy) want.Add(_findBones ??= SkeletonLines(2)); // more may come from Jira
        else if (found.Count == 0 && _findError is null) want.Add(_findNone ??= Text("No issues match the search", "BodyTextBlockStyle", Theme.B(Theme.Current.Text3)));
        Sync(c.Panel, want);
        if (_aiSearch is null) BoardShown(found);
        if (!more) return;
        var run = _findRun;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { if (run == _findRun) RenderFound(); });
    }

    // ---- Pinned and Watching --------------------------------------------------------------------------------------

    /// <summary>A card at the board's top that folds to its header; its rows are asked for only while it's open.</summary>
    private UIElement Section(string id, string title, int count, Func<StackPanel, IEnumerable<UIElement>> rows)
    {
        var c = KeptCard(id);
        if (c.Fold is null)
        {
            c.Fold = new FontIcon
            {
                FontSize = 10,
                Foreground = Theme.B(Theme.Current.Text2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
            };
            c.Head.Children.Add(c.Fold);
            c.Title.Margin = new Thickness(20, 0, 0, 0);
            HeadButton(c, $"Fold or open {title}", () => ToggleFold(id));
        }
        var folded = _host.Settings.FoldedSections.Contains(id);
        c.Fold.Glyph = folded ? "\uE76C" : "\uE70D"; // chevron: right, down
        SetText(c.Title, title);
        SetText(c.Count, count.ToString(System.Globalization.CultureInfo.CurrentCulture));
        Sync(c.Panel, folded ? [c.Head] : [c.Head, .. rows(c.Panel)]);
        return c.Card;
    }

    /// <summary>Folds the section or opens it, saved at once.</summary>
    private void ToggleFold(string id)
    {
        var fold = !_host.Settings.FoldedSections.Contains(id);
        void Change(CrewSettings x)
        {
            x.FoldedSections.Remove(id);
            if (fold) x.FoldedSections.Add(id);
        }
        Change(_host.Settings);
        var onDisk = _host.SettingsStore.Load();
        Change(onDisk);
        _host.SettingsStore.Save(onDisk);
        RenderBoard();
    }

    private IReadOnlyList<JiraIssue>? _watched; // the open issues watched in Jira; null until read
    private HashSet<string> _watchedDone = new(StringComparer.OrdinalIgnoreCase); // keys of the done ones
    private readonly Dictionary<string, WatchEdit> _watchEdits = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan WatchedEvery = TimeSpan.FromMinutes(1);
    private DateTimeOffset _watchedAt;
    private bool _readingWatched;

    private JiraIssue? Watched(string key) => _watched?.FirstOrDefault(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    private bool IsWatched(string key) => Watched(key) is not null || _watchedDone.Contains(key);

    /// <summary>The Watching card; null when nothing open is watched.</summary>
    private UIElement? WatchingCard(IReadOnlyList<JiraIssue> watched)
    {
        if (watched.Count == 0) return null;
        var more = false;
        var card = Section("watching", "Watching", watched.Count,
            _ => CopyRows(_watchRows, BoardView.Rows(watched, _host.Settings, DateTimeOffset.UtcNow, PeopleNames.Of), out more));
        if (more) PlaceBoardSoon();
        return card;
    }

    /// <summary>Reads what the user watches in Jira, when the window opens, about once a minute while Home is in front, and at once on Refresh.</summary>
    private async Task LoadWatchedAsync(bool force = false)
    {
        if (_readingWatched || !_host.IsConfigured || (!force && DateTimeOffset.UtcNow - _watchedAt < WatchedEvery)) return;
        _readingWatched = true;
        _watchedAt = DateTimeOffset.UtcNow;
        try
        {
            var list = await Task.Run(() => _host.Jira.SearchAsync(BoardWatches.Jql, CancellationToken.None, max: BoardWatches.Max));
            var now = DateTimeOffset.UtcNow;
            foreach (var old in _watchEdits.Where(e => now - e.Value.At >= BoardWatches.EditHolds).Select(e => e.Key).ToList()) _watchEdits.Remove(old);
            list = BoardWatches.With(list, _watchEdits.Values.Where(e => !BoardWatches.IsDone(e.Issue)), now);
            if (force || _watched is null || BoardWatches.Left(_watched, list, _watchEdits))
            {
                var done = await Task.Run(() => _host.Jira.UpdatedKeysAsync(BoardWatches.DoneJql, CancellationToken.None));
                _watchedDone = done.Select(d => d.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var e in _watchEdits.Values) MarkDone(e);
                list = BoardWatches.With(list, _watchEdits.Values.Where(e => !BoardWatches.IsDone(e.Issue)), now); // an edit made meanwhile
            }
            var same = _watched is { } had && had.Select(Face).SequenceEqual(list.Select(Face));
            _watched = list;
            if (same) return;
            Log.Write($"watching: {list.Count} open issues, {_watchedDone.Count} done");
            PlaceBoardSoon();
        }
        catch (Exception ex) { Log.Write("watching: " + ex.Message); }
        finally { _readingWatched = false; }

        static (string, DateTimeOffset, string) Face(JiraIssue i) => (i.Key, i.Updated, i.Status);
    }

    /// <summary>A Watch or Unwatch made here, on the done issues' keys.</summary>
    private void MarkDone(WatchEdit e)
    {
        if (!e.On) _watchedDone.Remove(e.Issue.Key);
        else if (BoardWatches.IsDone(e.Issue)) _watchedDone.Add(e.Issue.Key);
    }

    /// <summary>Watches the issue in Jira, or stops watching it: shown at once, put back if Jira refuses.</summary>
    private async Task ToggleWatchAsync(string key)
    {
        if (_watched is null || CopyOf(key) is not { } issue) return;
        var edit = new WatchEdit(issue, !IsWatched(key), DateTimeOffset.UtcNow);
        Show(edit);
        try
        {
            await _host.WatchAsync(key, edit.On, CancellationToken.None);
            Log.Write($"board: {(edit.On ? "watching" : "stopped watching")} {key}");
            Toast((FrameworkElement)Content, !edit.On ? $"Stopped watching {key}"
                : BoardWatches.IsDone(issue) ? $"Watching {key}. It's done, so Watching doesn't list it." : $"Watching {key}");
        }
        catch (Exception ex)
        {
            Log.Write($"board: watch {key}: {ex.Message}");
            Show(edit with { On = !edit.On });
            _watchEdits.Remove(key);
            Toast((FrameworkElement)Content, $"Couldn't {(edit.On ? "watch" : "stop watching")} {key}: {ex.Message}", error: true);
        }

        void Show(WatchEdit e)
        {
            _watchEdits[key] = e;
            MarkDone(e);
            if (!e.On || !BoardWatches.IsDone(e.Issue)) _watched = BoardWatches.With(_watched ?? [], [e], e.At);
            PlaceBoardSoon();
        }
    }
}
