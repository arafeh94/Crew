using System.Globalization;
using Crew.App.Services;
using Crew.Core.Ai;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The AI log: every question Crew asked AI on a day (<see cref="AiLog"/>), newest first. Totals on top (tokens, calls,
/// errors, time), a search, the features as filter chips, and one row per call that opens to its whole prompt and
/// answer. Rows are kept by call id: a call that changes (running → answered) changes its row in place, a new call
/// builds only its own row, and a filter or search re-arranges the kept rows.
/// </summary>
public sealed class AiLogPage
{
    private const string AllTag = "", ErrorsTag = "\u0001errors";
    /// <summary>The most of a prompt or answer drawn in a row (Copy takes all of it): a 90,000-character TextBlock is slow.</summary>
    private const int ShownChars = 20_000;

    private readonly AiLog _log;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private readonly StackPanel _list = new() { Spacing = 1 };
    private readonly Border _listBox;
    private readonly TextBlock _empty;
    private readonly TextBox _search = new() { PlaceholderText = "Search the log: feature, issue, model, prompt, answer" };
    private readonly FilterChips _chips = new();
    private readonly GridPicker _dayPicker = new(columns: 1) { Header = "Day" };
    private readonly TextBlock _footer;
    private readonly Dictionary<string, Row> _rows = [];
    private readonly (TextBlock Value, TextBlock Sub) _tokens, _calls, _errors, _time;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateOnly _day;
    private bool _dayPicked; // an older day was picked by hand: the page stays on it
    private DateOnly _today; // the day the picker's "Today" was named for
    private string _filter = AllTag;
    private const int PageRows = 60;
    private int _limit = PageRows;
    private readonly Button _older = CrewButton("\uE74A", "Show older", text: true);
    private List<AiCall> _dayCalls = [];

    public FrameworkElement Root { get; }

    private sealed class Row
    {
        public required Border Card { get; init; }
        public required Ellipse Dot { get; init; }
        public required TextBlock Time { get; init; }
        public required TextBlock Feature { get; init; }
        public required TextBlock Issue { get; init; }
        public required TextBlock Line { get; init; }
        public required TextBlock Model { get; init; }
        public required TextBlock Tokens { get; init; }
        public required TextBlock Cached { get; init; }
        public required TextBlock Duration { get; init; }
        public required FontIcon Chevron { get; init; }
        public required StackPanel Body { get; init; }
        public AiCall Call { get; set; } = null!;
        public FrameworkElement? Detail { get; set; }
        public bool Open { get; set; }
    }

    public AiLogPage(AiLog log)
    {
        _log = log;
        var p = Theme.Current;
        _day = log.LatestDay();

        var title = new TextBlock { Text = "AI log", FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) };
        var note = new TextBlock
        {
            Text = "Every question Crew asks AI: which feature asked, the model, the tokens, how long, and what came back.",
            Foreground = Theme.B(p.Text2), TextWrapping = TextWrapping.Wrap,
        };
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new StackPanel { Spacing = 4, Children = { title, note } });
        var day = (FrameworkElement)_dayPicker.Root;
        day.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(day, 1);
        head.Children.Add(day);
        _dayPicker.Changed += tag =>
        {
            if (!DateOnly.TryParse(tag, CultureInfo.InvariantCulture, out var d) || d == _day) return;
            _day = d;
            _dayPicked = d != _log.LatestDay();
            _limit = PageRows;
            LoadDay();
        };

        var stats = new Grid { ColumnSpacing = 12 };
        (TextBlock, TextBlock) Stat(int column, string label)
        {
            var value = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) };
            var sub = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text2), TextTrimming = TextTrimming.CharacterEllipsis };
            var card = new Border
            {
                Background = Theme.B(p.Card), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12, 14, 12),
                Child = new StackPanel { Spacing = 2, Children = { new TextBlock { Text = label, FontSize = 12, Foreground = Theme.B(p.Text2) }, value, sub } },
            };
            stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(card, column);
            stats.Children.Add(card);
            return (value, sub);
        }
        _tokens = Stat(0, "Tokens");
        _calls = Stat(1, "Calls");
        _errors = Stat(2, "Errors");
        _time = Stat(3, "Average time");

        var searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        searchDelay.Tick += (_, _) => { searchDelay.Stop(); Arrange(); };
        _search.TextChanged += (_, _) => { searchDelay.Stop(); searchDelay.Start(); };
        _chips.Picked += tag => { _filter = tag; Arrange(); };

        _empty = new TextBlock { Foreground = Theme.B(p.Text2), Margin = new Thickness(16, 72, 16, 72), HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        _listBox = new Border
        {
            Background = Theme.B(p.Border), BorderBrush = Theme.B(p.Border), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Child = _list,
        };
        _footer = new TextBlock { FontSize = 12, Foreground = Theme.B(p.Text2) };

        var column = new StackPanel
        {
            Spacing = 16, Padding = new Thickness(28, 20, 28, 28), MaxWidth = 1280,
            Children = { head, stats, SearchField(_search), _chips.Root, _listBox, _older, _empty, _footer },
        };
        Root = new Grid { Background = Theme.B(p.Page), Children = { new ScrollViewer { Content = Centred(column) } } };

        _older.Click += (_, _) => { _limit += PageRows; Arrange(); };
        _tick.Tick += (_, _) => Tick();
        _log.Changed += call => _ui.TryEnqueue(() => OnChanged(call));
        Root.Loaded += (_, _) => Follow();
        LoadDay();
    }

    /// <summary>
    /// The newest day with calls, so the page isn't empty after midnight, until an older one is picked. Also names the
    /// days again ("Today") when the date has changed. <paramref name="opened"/>: the tab was opened anew, so a day
    /// picked before doesn't count.
    /// </summary>
    public void Follow(bool opened = false)
    {
        if (opened) _dayPicked = false;
        var latest = _log.LatestDay();
        if (!_dayPicked && latest != _day) { _day = latest; LoadDay(); }
        else if (_today != AiLog.DayOf(DateTimeOffset.Now)) FillDays();
    }

    /// <summary>The day's calls from the log, and the page drawn for them (rows kept for calls already drawn).</summary>
    private void LoadDay()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _dayCalls = [.. _log.Day(_day)];
        FillDays();
        Arrange();
        Log.Write($"timing: ai log {_day:yyyy-MM-dd}, {_dayCalls.Count} calls, drawn in {sw.ElapsedMilliseconds} ms");
    }

    private void FillDays()
    {
        var today = _today = AiLog.DayOf(DateTimeOffset.Now);
        string Name(DateOnly d) => d == today ? "Today" : d == today.AddDays(-1) ? "Yesterday" : d.ToString("ddd d MMM", CultureInfo.CurrentCulture);
        _dayPicker.Set([.. _log.Days().Select(d => (d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Name(d), "\uE787"))],
            _day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    /// <summary>A call started or ended: its row changes in place (or is built), and the totals and chips follow.</summary>
    private void OnChanged(AiCall call)
    {
        var day = AiLog.DayOf(call.At);
        if (day > _day && !_dayPicked) { Follow(); return; } // the first call of a new day: the page moves on to it
        if (day != _day) return;
        var at = _dayCalls.FindIndex(c => c.Id == call.Id);
        if (at >= 0) _dayCalls[at] = call;
        else _dayCalls.Add(call);
        if (_rows.TryGetValue(call.Id, out var row)) Fill(row, call);
        Arrange();
    }

    /// <summary>The kept rows for the chip and search, newest first; totals and chips for the whole day.</summary>
    private void Arrange()
    {
        var p = Theme.Current;
        var calls = _dayCalls;
        Totals(calls);

        var features = calls.GroupBy(c => c.Feature).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => (Tag: g.Key, Label: g.Key, Count: g.Count())).ToList();
        if (_filter != AllTag && _filter != ErrorsTag && features.All(f => f.Tag != _filter)) _filter = AllTag;
        _chips.Set([(AllTag, "All", calls.Count), (ErrorsTag, "Errors", calls.Count(c => c.Failed)), .. features], _filter);

        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var shown = calls.Where(c => _filter == AllTag || (_filter == ErrorsTag ? c.Failed : c.Feature == _filter))
            .Where(c => words.All(w => Matches(c, w)))
            .OrderByDescending(c => c.At).ToList();

        // The newest rows only, more on "Show older": building hundreds of rows at once is what made the Inbox lag.
        _older.Visibility = shown.Count > _limit ? Visibility.Visible : Visibility.Collapsed;
        var want = shown.Take(_limit).Select(c => RowOf(c).Card).ToList();
        if (!_list.Children.SequenceEqual(want))
        {
            _list.Children.Clear();
            foreach (var card in want) _list.Children.Add(card);
        }
        _listBox.Visibility = want.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility = want.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        _empty.Text = calls.Count == 0 ? "No AI calls on this day yet." : "No call matches the filter or search.";
        _footer.Text = $"Kept on this PC for {AiLog.KeepDays} days";
        if (calls.Any(c => c.Running)) _tick.Start(); else _tick.Stop();
    }

    private static bool Matches(AiCall c, string w) =>
        new[] { c.Feature, c.IssueKey, c.Provider, c.Model, c.Route, c.Prompt, c.Answer, c.Error }
            .Any(s => s?.Contains(w, StringComparison.CurrentCultureIgnoreCase) == true);

    private void Totals(IReadOnlyList<AiCall> calls)
    {
        var p = Theme.Current;
        long tin = calls.Sum(c => c.TokensIn), tout = calls.Sum(c => c.TokensOut);
        _tokens.Value.Text = AiLog.Short(tin + tout);
        var cached = calls.Sum(c => c.TokensCached);
        _tokens.Sub.Text = cached > 0 ? $"{AiLog.Short(calls.Sum(c => c.TokensNew))} new · {AiLog.Short(cached)} cached · {AiLog.Short(tout)} out"
            : $"{AiLog.Short(tin)} in · {AiLog.Short(tout)} out";

        var running = calls.Count(c => c.Running);
        _calls.Value.Text = calls.Count.ToString(CultureInfo.CurrentCulture);
        var asked = calls.Sum(c => (long)c.Calls);
        _calls.Sub.Text = asked > 0 ? ModelCalls(asked) + (running > 0 ? $" · {running} running" : "")
            : running > 0 ? $"{running} running now" : "none running";
        _calls.Sub.Foreground = Theme.B(running > 0 ? p.AccentText : p.Text2);

        var failed = calls.Where(c => c.Failed).ToList();
        _errors.Value.Text = failed.Count.ToString(CultureInfo.CurrentCulture);
        _errors.Value.Foreground = Theme.B(failed.Count > 0 ? p.CriticalText : p.Text1);
        _errors.Sub.Text = failed.MaxBy(c => c.At) is { } last ? $"latest {last.At.ToLocalTime():HH:mm} · {last.Provider ?? last.Feature}" : "none";

        var done = calls.Where(c => !c.Running).ToList();
        _time.Value.Text = done.Count > 0 ? Duration((long)done.Average(c => c.DurationMs)) : "—";
        _time.Sub.Text = done.MaxBy(c => c.DurationMs) is { } slow ? $"slowest {Duration(slow.DurationMs)} · {slow.Feature}" : "";
    }

    /// <summary>The row for a call: built the first time it shows, then kept.</summary>
    private Row RowOf(AiCall call)
    {
        if (_rows.TryGetValue(call.Id, out var kept))
        {
            if (!ReferenceEquals(kept.Call, call)) Fill(kept, call);
            return kept;
        }
        var p = Theme.Current;
        TextBlock T(double size, string brush, bool bold = false) => new()
        {
            FontSize = size, Foreground = Theme.B(brush), VerticalAlignment = VerticalAlignment.Center,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        };
        var time = T(12, p.Text2);
        time.FontFamily = SettingsKit.Mono;
        var feature = T(13, p.Text1, bold: true);
        var issue = T(12, p.AccentText);
        var line = T(12, p.Text2);
        line.TextTrimming = TextTrimming.CharacterEllipsis;
        line.TextWrapping = TextWrapping.NoWrap;
        var model = T(12, p.Text2);
        var tokens = T(12, p.Text2);
        tokens.HorizontalTextAlignment = TextAlignment.Right;
        var cached = T(12, p.Text3);
        cached.HorizontalTextAlignment = TextAlignment.Right;
        var spent = new StackPanel { Spacing = 3, Width = 140, VerticalAlignment = VerticalAlignment.Center, Children = { tokens, cached } };
        var duration = T(12, p.Text2);
        duration.HorizontalTextAlignment = TextAlignment.Right;
        duration.Width = 56;
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 11, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        var dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };

        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { time, feature, issue } };
        var texts = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { top, line } };
        var chip = new Border
        {
            Background = Theme.B(p.Card2), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 2, 8, 3),
            VerticalAlignment = VerticalAlignment.Center, MaxWidth = 300, Child = model,
        };
        model.TextTrimming = TextTrimming.CharacterEllipsis;
        var grid = new Grid { ColumnSpacing = 12 };
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        UIElement[] cells = [dot, texts, chip, spent, duration, chevron];
        for (var i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn((FrameworkElement)cells[i], i);
            grid.Children.Add(cells[i]);
        }
        // Only the header opens and closes the row: selecting text in the open prompt, or Copy, mustn't close it.
        var header = new Border { Background = Theme.B(p.Card), Padding = new Thickness(14, 10, 14, 10), Child = grid };
        var body = new StackPanel { Children = { header } };
        var card = new Border { Background = Theme.B(p.Card), Child = body };
        var row = new Row
        {
            Card = card, Dot = dot, Time = time, Feature = feature, Issue = issue, Line = line, Model = model,
            Tokens = tokens, Cached = cached, Duration = duration, Chevron = chevron, Body = body,
        };
        Pressable(header, () => Toggle(row));
        Fill(row, call);
        _rows[call.Id] = row;
        return row;
    }

    /// <summary>A row's texts and colours for the call as it is now (and its detail, if open).</summary>
    private void Fill(Row row, AiCall c)
    {
        var p = Theme.Current;
        row.Call = c;
        row.Dot.Fill = Theme.B(c.Running ? p.Accent : c.Failed ? p.Critical : p.Success);
        row.Time.Text = c.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        row.Feature.Text = c.Feature;
        row.Issue.Text = c.IssueKey ?? "";
        row.Issue.Visibility = c.IssueKey is null ? Visibility.Collapsed : Visibility.Visible;
        row.Model.Text = Who(c);
        // Relay says how much came from the cache and how often the model was called: a second line. Others: in and out.
        var split = c.Calls > 0 || c.TokensCached > 0;
        row.Tokens.Text = c.Tokens == 0 ? "—" : split ? $"{AiLog.Short(c.TokensNew)} new · {AiLog.Short(c.TokensOut)} out"
            : $"{AiLog.Short(c.TokensIn)} in · {AiLog.Short(c.TokensOut)} out";
        row.Cached.Text = string.Join(" · ", new[]
        {
            c.Calls > 0 ? (c.Calls == 1 ? "1 call" : $"{c.Calls} calls") : null, c.TokensCached > 0 ? AiLog.Short(c.TokensCached) + " cached" : null,
        }.OfType<string>());
        row.Cached.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        Live(row);
        if (row.Open)
        {
            if (row.Detail is not null) row.Body.Children.Remove(row.Detail);
            row.Detail = Detail(c);
            row.Body.Children.Add(row.Detail);
        }
    }

    /// <summary>The parts of a row that change while a call runs: its line and its time.</summary>
    private static void Live(Row row)
    {
        var p = Theme.Current;
        var c = row.Call;
        if (c.Running)
        {
            var secs = (long)(DateTimeOffset.Now - c.At).TotalMilliseconds;
            row.Line.Text = $"Running · {Duration(secs)}";
            row.Line.Foreground = Theme.B(p.AccentText);
            row.Duration.Text = Duration(secs);
            return;
        }
        row.Duration.Text = Duration(c.DurationMs);
        if (c.Failed)
        {
            row.Line.Text = OneLine(c.Error);
            row.Line.Foreground = Theme.B(p.CriticalText);
        }
        else
        {
            row.Line.Text = c.Answer is { Length: > 0 } a ? OneLine(a) : "No answer";
            row.Line.Foreground = Theme.B(c.Answer is { Length: > 0 } ? p.Text2 : p.Text3);
        }
    }

    private void Tick()
    {
        foreach (var row in _rows.Values.Where(r => r.Call.Running)) Live(row);
        var running = _dayCalls.Count(c => c.Running);
        if (running == 0) _tick.Stop();
    }

    private void Toggle(Row row)
    {
        row.Open = !row.Open;
        row.Chevron.Glyph = row.Open ? "\uE70D" : "\uE76C";
        if (row.Detail is not null) { row.Body.Children.Remove(row.Detail); row.Detail = null; }
        if (!row.Open) return;
        row.Detail = Detail(row.Call);
        row.Body.Children.Add(row.Detail);
    }

    /// <summary>An open row: how it ran, then the whole prompt and the whole answer (or error), each with Copy.</summary>
    private FrameworkElement Detail(AiCall c)
    {
        var p = Theme.Current;
        var how = new List<string>
        {
            c.Kind switch { "task" => "Relay agent task", "decide" => "Jeff decision", _ => "Relay ask" },
        };
        if (c.Mode is { Length: > 0 } mode) how.Add(mode);
        if (c.Route is { Length: > 0 } route) how.Add("route " + route);
        if (c.Resumed) how.Add("went on in the same session");
        how.Add($"prompt {c.Prompt.Length.ToString("N0", CultureInfo.CurrentCulture)} characters");
        if (c.Attachments > 0) how.Add(c.Attachments == 1 ? "1 attachment" : $"{c.Attachments} attachments");
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        meta.Children.Add(new TextBlock { Text = string.Join(" · ", how), FontSize = 12, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center });
        if (c.IssueKey is { } key)
        {
            var open = CrewButton("\uE8A7", "Open " + key, text: true);
            open.Click += (_, _) => App.OpenIssue(key);
            meta.Children.Add(open);
        }

        var panes = new Grid { ColumnSpacing = 12 };
        panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var prompt = Pane("Prompt", c.Prompt, p.Text2);
        var answer = c.Failed ? Pane("Error", c.Error ?? "", p.CriticalText)
            : c.Running ? Pane("Answer", "Waiting for the answer…", p.Text3)
            : Pane("Answer", c.Answer ?? "", p.Text2);
        Grid.SetColumn(answer, 1);
        panes.Children.Add(prompt);
        panes.Children.Add(answer);
        var detail = new StackPanel { Spacing = 10, Margin = new Thickness(34, 0, 14, 14), Children = { meta } };
        if (c.Steps is { Count: > 0 } steps)
        {
            var width = steps.Count.ToString(CultureInfo.InvariantCulture).Length;
            detail.Children.Add(new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = $"Steps · {steps.Count}", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text2) },
                    Box(string.Join("\n", steps.Select((s, i) => (i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(width) + "  " + OneLine(s))), p.Text2, 200),
                },
            });
        }
        detail.Children.Add(panes);
        return detail;
    }

    private FrameworkElement Pane(string label, string text, string brush)
    {
        var p = Theme.Current;
        var copy = CrewButton("\uE8C8", "Copy", text: true);
        copy.Click += (_, _) =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Toast(copy, $"{label} copied");
        };
        var head = new Grid();
        head.Children.Add(new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center });
        copy.HorizontalAlignment = HorizontalAlignment.Right;
        head.Children.Add(copy);
        var shown = text.Length > ShownChars
            ? text[..ShownChars] + $"\n\n… {(text.Length - ShownChars).ToString("N0", CultureInfo.CurrentCulture)} more characters (Copy takes all of it)"
            : text;
        return new StackPanel { Spacing = 6, Children = { head, Box(shown.Length > 0 ? shown : "(empty)", brush, 360) } };
    }

    /// <summary>Text as it was sent or came back, in a dark box that scrolls past <paramref name="tall"/>.</summary>
    private static Border Box(string text, string brush, double tall)
    {
        var p = Theme.Current;
        var body = new TextBlock
        {
            Text = text, FontFamily = SettingsKit.Mono, FontSize = 11.5, LineHeight = 17,
            Foreground = Theme.B(brush), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
        };
        return new Border
        {
            Background = Theme.B(p.Strip), CornerRadius = new CornerRadius(6), Padding = new Thickness(10),
            Child = new ScrollViewer { Content = body, MaxHeight = tall, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
        };
    }

    private static string ModelCalls(long n) => n == 1 ? "1 model call" : $"{n.ToString("N0", CultureInfo.CurrentCulture)} model calls";

    /// <summary>"provider · model", or the route while Relay hasn't said which model answered.</summary>
    private static string Who(AiCall c) =>
        c.Provider is { Length: > 0 } provider ? (c.Model is { Length: > 0 } m ? $"{provider} · {m}" : provider)
        : c.Route is { Length: > 0 } r ? "route " + r
        : c.Model ?? "Relay default";

    private static string OneLine(string? text)
    {
        var flat = string.Join(' ', (text ?? "").Split((char[])['\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return flat.Length > 240 ? flat[..240] + "…" : flat;
    }

    /// <summary>0.4 s, 6.1 s, 41 s, 2 min 5 s.</summary>
    public static string Duration(long ms) => ms switch
    {
        < 10_000 => (ms / 1000.0).ToString("0.0", CultureInfo.CurrentCulture) + " s",
        < 60_000 => (ms / 1000) + " s",
        _ => $"{ms / 60_000} min {ms / 1000 % 60} s",
    };
}
