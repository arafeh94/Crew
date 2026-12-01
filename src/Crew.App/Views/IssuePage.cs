using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// One issue, shown in a tab of the main window: AI summary + health + suggested actions (from the supported list),
/// manual actions, and the facts (description, comments, history).
/// </summary>
public sealed class IssuePage
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly string _key;
    private readonly TextBlock _title = Text("", "SubtitleTextBlockStyle");
    private readonly TextBlock _meta = Text("", "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
    private readonly TextBlock _hint = Text("", "BodyTextBlockStyle", "SystemFillColorSuccessBrush");
    private readonly StackPanel _ai = new() { Spacing = 10 };
    private readonly StackPanel _suggested = new() { Spacing = 14 };
    private readonly StackPanel _manual = new() { Spacing = 14 };
    private readonly StackPanel _facts = new() { Spacing = 16 };
    private IssueContext? _ctx;

    private readonly Action _back;

    public IssuePage(string key, Action back)
    {
        _key = key.ToUpperInvariant();
        _back = back;
        Root = Layout();
        // Skeleton for the facts until the issue is read.
        foreach (var lines in new[] { 5, 4, 3 })
            _facts.Children.Add(Card(new StackPanel { Spacing = 12, Children = { Bone(120, 20, 5), SkeletonLines(lines) } }));
        _ = LoadAsync(analyze: true);
    }

    public string Key => _key;
    public UIElement Root { get; }

    /// <summary>Raised when the issue's summary is known (for the tab header).</summary>
    public event Action<string>? TitleChanged;

    private UIElement Layout()
    {
        var open = IconButton("\uE8A7", "Open in Jira");
        open.Click += async (_, _) => await Windows.System.Launcher.LaunchUriAsync(new Uri(_host.Settings.IssueUrl(_key)));
        var reanalyze = IconButton("\uE895", "Ask AI again");
        reanalyze.Click += async (_, _) => { _forceExtended = true; await LoadAsync(analyze: true, force: true); };

        var header = new Grid { Padding = new Thickness(24, 16, 24, 8), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var back = IconButton("\uE72B", "Back to the board");
        back.VerticalAlignment = VerticalAlignment.Center;
        back.Click += (_, _) => _back();
        var keyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { back, Text(_key, "TitleTextBlockStyle") } };
        var titles = new StackPanel { Spacing = 4, Children = { keyRow, _title, _meta, _hint } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top, Children = { reanalyze, open } };
        Grid.SetColumn(buttons, 1);
        header.Children.Add(titles);
        header.Children.Add(buttons);

        var left = new ScrollViewer
        {
            Padding = new Thickness(24, 8, 12, 24),
            Content = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    Card(new StackPanel { Spacing = 10, Children = { Text("AI summary", "SubtitleTextBlockStyle"), _ai } }),
                    Card(new StackPanel { Spacing = 10, Children = { Text("Suggested actions", "SubtitleTextBlockStyle"), _suggested } }),
                    Card(new StackPanel { Spacing = 10, Children = { Text("Other actions", "SubtitleTextBlockStyle"), _manual } }),
                },
            },
        };
        var right = new ScrollViewer { Padding = new Thickness(12, 8, 24, 24), Content = _facts };

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        body.Children.Add(left);
        body.Children.Add(right);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(body, 1);
        root.Children.Add(header);
        root.Children.Add(body);
        return root;
    }

    /// <param name="force">Ask the AI even if the issue is unchanged since the saved answer ("Ask AI again").</param>
    private async Task LoadAsync(bool analyze, bool force = false)
    {
        if (analyze) ShowAiBusy("Reading the issue…");
        try
        {
            _ctx = await _host.LoadIssueAsync(_key, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _ai.Children.Clear();
            _ai.Children.Add(Text(ex is JiraException je ? je.Message : "Couldn't load the issue: " + ex.Message, "BodyTextBlockStyle", "SystemFillColorCriticalBrush"));
            return;
        }
        RenderFacts(_ctx);
        RenderManual(_ctx);
        if (!analyze) return;

        ShowAiBusy("Asking the AI…");
        try { RenderInsight(await _host.AnalyzeIssueAsync(_ctx, CancellationToken.None, force)); }
        catch (Exception ex) { RenderInsight(new IssueInsight(null, "ok", [], null, "AI unavailable: " + ex.Message)); }
    }

    private void ShowAiBusy(string text)
    {
        _ai.Children.Clear();
        _suggested.Children.Clear();
        _ai.Children.Add(Bone(70, 18, 4));
        _ai.Children.Add(SkeletonLines(3));
        _suggested.Children.Add(SkeletonCards(2));
    }

    private IssueInsight? _insight; // the suggestions shown, redrawn with their status after an action runs

    private void RenderInsight(IssueInsight ins)
    {
        _insight = ins;
        _ai.Children.Clear();
        _suggested.Children.Clear();
        if (ins.Unavailable is { } u)
        {
            _ai.Children.Add(Text(u, "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
            _suggested.Children.Add(Text("Use the actions below.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
            return;
        }
        _ai.Children.Add(HealthPill(ins.Health));
        _ai.Children.Add(Highlighted(ins.Summary ?? "No summary."));
        _ai.Children.Add(MoreDetail());
        var when = ins.At is { } at ? at.ToLocalTime().ToString("ddd HH:mm") : "";
        _ai.Children.Add(Text(ins.Cached
            ? $"Saved answer from {when} ({ins.DraftedBy}): the issue hasn't changed since. Use ⇄ (top right) to ask again."
            : $"Written by {ins.DraftedBy} from the description, history and comments · AI-written, check before acting", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));

        RenderSuggested(ins);
    }

    /// <summary>The suggestions; one already carried out since the AI wrote it shows its status ("✓ Replied") instead of controls.</summary>
    private void RenderSuggested(IssueInsight ins)
    {
        _suggested.Children.Clear();
        if (ins.Actions.Count == 0)
            _suggested.Children.Add(Text("Nothing to do right now.", "BodyTextBlockStyle", "TextFillColorSecondaryBrush"));
        var since = ins.At ?? DateTimeOffset.UtcNow.AddDays(-Crew.Core.State.ActionTaken.ShowForDays);
        var taken = _host.State.Actions(_key, since).ToList();
        var first = true;
        foreach (var a in ins.Actions)
        {
            var spec = new ActionSpec(a.Type, a.Label, a.Reason, a.Comment, a.Transition?.Name, a.Assignee);
            if (ActionControls.TakenFor(spec, taken, _ctx?.Transitions) is { } t)
            {
                taken.Remove(t); // one action marks one suggestion
                _suggested.Children.Add(ActionControls.BuildTaken(spec, t));
                continue;
            }
            _suggested.Children.Add(ActionControls.Build(spec, _key, null, Done, null, primary: first));
            first = false;
        }
    }

    private bool _forceExtended;

    /// <summary>"More detail": the longer AI write-up in sections, loaded on demand and cached.</summary>
    private UIElement MoreDetail()
    {
        var holder = new StackPanel { Spacing = 10 };
        var link = new HyperlinkButton { Padding = new Thickness(0) };
        void SetLink(bool open) => link.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new FontIcon { Glyph = open ? "\uE70E" : "\uE70D", FontSize = 11 }, new TextBlock { Text = open ? "Less" : "More detail" } },
        };
        SetLink(false);
        var body = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };
        var loaded = false;
        link.Click += async (_, _) =>
        {
            var open = body.Visibility == Visibility.Collapsed;
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            SetLink(open);
            if (!open || loaded || _ctx is null) return;
            body.Children.Clear();
            foreach (var n in new[] { 2, 2, 3 }) body.Children.Add(new StackPanel { Spacing = 6, Children = { Bone(90, 11), SkeletonLines(n) } });
            try
            {
                var x = await _host.ExplainIssueAsync(_ctx, CancellationToken.None, _forceExtended);
                _forceExtended = false;
                RenderExtended(body, x);
                loaded = x.Unavailable is null;
            }
            catch (Exception ex)
            {
                body.Children.Clear();
                body.Children.Add(Text("More detail unavailable: " + ex.Message, "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
            }
        };
        holder.Children.Add(link);
        holder.Children.Add(body);
        return holder;
    }

    private static void RenderExtended(StackPanel body, ExtendedInsight x)
    {
        body.Children.Clear();
        if (x.Unavailable is { } u)
        {
            body.Children.Add(Text(u, "BodyTextBlockStyle", "SystemFillColorCautionBrush"));
            return;
        }
        static UIElement Label(string t) => new TextBlock { Text = t.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 80, Foreground = Brush("TextFillColorTertiaryBrush") };
        void Section(string title, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            body.Children.Add(new StackPanel { Spacing = 3, Children = { Label(title), Highlighted(text) } });
        }
        void List(string title, IReadOnlyList<string> items)
        {
            if (items.Count == 0) return;
            var p = new StackPanel { Spacing = 3 };
            p.Children.Add(Label(title));
            foreach (var i in items) p.Children.Add(Highlighted("•  " + i));
            body.Children.Add(p);
        }
        Section("About", x.About);
        Section("Where it stands", x.State);
        Section("History", x.History);
        List("Open questions", x.OpenQuestions);
        List("Next steps", x.NextSteps);
        List("Signals", x.Signals ?? []);
        var when = x.At is { } at ? at.ToLocalTime().ToString("ddd HH:mm") : "";
        body.Children.Add(Text(x.Cached ? $"Saved answer from {when} ({x.DraftedBy}); the issue hasn't changed since." : $"Written by {x.DraftedBy}", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
    }

    private static Border HealthPill(string health)
    {
        var hex = Theme.Health(health);
        var text = health switch { "critical" => "CRITICAL", "at-risk" => "AT RISK", _ => "OK" };
        return new Border
        {
            Background = Theme.Soft(hex),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 2, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 40, Foreground = Theme.B(hex) },
        };
    }
    private void Done(string message)
    {
        _hint.Text = "✓ " + message;
        if (_insight is { Unavailable: null } ins) RenderSuggested(ins); // the done suggestion shows its status
        _ = LoadAsync(analyze: false); // refresh facts and the manual pickers
    }

    private void RenderManual(IssueContext ctx)
    {
        _manual.Children.Clear();
        var i = ctx.Issue;

        _manual.Children.Add(Text("Comment", "BodyStrongTextBlockStyle"));
        _manual.Children.Add(ActionControls.Build(new ActionSpec(SupportedActions.Comment, "Post comment", null, "", null, null), _key, null, Done, null, primary: false));

        if (ctx.Transitions.Count > 0)
        {
            var move = new GridPicker(minWidth: 240) { Placeholder = $"Move from {i.Status} to…" };
            move.Set(ctx.Transitions.Select(t => (t.Name, t.Name.Equals(t.ToStatus, StringComparison.OrdinalIgnoreCase) ? t.ToStatus : $"{t.Name} → {t.ToStatus}", Glyphs.Status(t.ToStatus, t.ToCategory))).ToList(), "");
            _manual.Children.Add(Text("Status", "BodyStrongTextBlockStyle"));
            _manual.Children.Add(PickAndRun(move, "", "Move", async name =>
            {
                var t = await _host.TransitionAsync(_key, name, CancellationToken.None);
                return $"{_key} moved to {t.ToStatus}.";
            }));
        }

        var assign = new PeoplePicker(240, pickGroups: false) { Placeholder = i.Assignee is null ? "Unassigned · assign to…" : $"{i.Assignee.DisplayName} · reassign to…" };
        assign.Set([], _host.Settings.Team.Where(m => m.AccountId != i.Assignee?.AccountId).ToList(), "");
        _manual.Children.Add(Text("Assignee", "BodyStrongTextBlockStyle"));
        _manual.Children.Add(PickAndRun(assign, "", "Assign", async id =>
        {
            var member = _host.Settings.Team.First(m => m.AccountId == id);
            await _host.AssignAsync(_key, member, CancellationToken.None);
            return $"{_key} assigned to {member.DisplayName}.";
        }));
        if (i.Assignee is not null)
            _manual.Children.Add(ActionControls.Build(new ActionSpec(SupportedActions.Unassign, $"Unassign {i.Assignee.DisplayName}", null, null, null, null), _key, null, Done, null, primary: false));
    }

    /// <summary>
    /// A picker and a button that is always clickable: with nothing picked it opens the picker,
    /// otherwise it runs the action for the picked value. Errors show under the row.
    /// </summary>
    private UIElement PickAndRun(IPicker pick, string glyph, string label, Func<string, Task<string>> run)
    {
        var button = CrewButton(glyph, label, primary: true);
        var error = Text("", "CaptionTextBlockStyle", "SystemFillColorCriticalBrush");
        error.Visibility = Visibility.Collapsed;
        button.Click += async (_, _) =>
        {
            if (pick.Selected is not { Length: > 0 } value)
            {
                pick.Open();
                return;
            }
            button.IsEnabled = false;
            var content = button.Content;
            button.Content = Bone(40, 10, 5); // skeleton while it runs
            error.Visibility = Visibility.Collapsed;
            try { Done(await run(value)); }
            catch (Crew.Core.Jira.JiraException ex) { error.Text = ex.Message; error.Visibility = Visibility.Visible; }
            catch (HttpRequestException ex) { error.Text = "Can't reach Jira: " + ex.Message; error.Visibility = Visibility.Visible; }
            catch (Exception ex) { error.Text = ex.Message; error.Visibility = Visibility.Visible; }
            finally
            {
                button.IsEnabled = true;
                button.Content = content;
            }
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { pick.Root, button } };
        return new StackPanel { Spacing = 6, Children = { row, error } };
    }

    /// <summary>
    /// Images pasted in Jira's editor carry no file name ("[image]"), so they are matched by order: the
    /// description, then comments oldest first, take the issue's image attachments in upload order, skipping
    /// attachments that a named image already refers to. Keys: the description string, or the comment.
    /// </summary>
    private static Dictionary<object, List<Crew.Core.Jira.JiraAttachment>> UnnamedImages(Crew.Core.Jira.IssueDetail i)
    {
        var result = new Dictionary<object, List<Crew.Core.Jira.JiraAttachment>>();
        var texts = new List<(object Key, string Text)> { (i.Description, i.Description) };
        texts.AddRange(i.Comments.OrderBy(c => c.Created).Select(c => ((object)c, c.Text)));
        var named = texts.SelectMany(t => Crew.Core.Jira.Adf.ImageTokens.Matches(t.Text).Select(m => m.Groups["name"].Value.Trim()))
            .Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pool = new Queue<Crew.Core.Jira.JiraAttachment>((i.Attachments ?? [])
            .Where(a => Images.IsImage(a.FileName) && !named.Contains(a.FileName))
            .OrderBy(a => long.TryParse(a.Id, out var n) ? n : long.MaxValue));
        foreach (var (key, text) in texts)
        {
            var count = Crew.Core.Jira.Adf.ImageTokens.Matches(text).Count(m => m.Groups["name"].Value.Trim().Length == 0);
            var list = new List<Crew.Core.Jira.JiraAttachment>();
            while (count-- > 0 && pool.Count > 0) list.Add(pool.Dequeue());
            result[key] = list;
        }
        return result;
    }

    /// <summary>
    /// Comment or description text (Crew's Markup, read from Jira's formatting) as WinUI blocks: paragraphs,
    /// bullet/numbered lists, **bold**, `inline code` in a monospace font, and code blocks in a shaded box.
    /// Each "[image: name]" becomes a link that opens the attachment in the OS image viewer; images with no
    /// name take <paramref name="unnamed"/> in order. Images with no matching attachment stay as plain text.
    /// </summary>
    private StackPanel FormattedText(string text, IReadOnlyList<Crew.Core.Jira.JiraAttachment> attachments, IReadOnlyList<Crew.Core.Jira.JiraAttachment> unnamed)
    {
        var panel = new StackPanel { Spacing = 8 };
        var nextUnnamed = 0;
        var mono = new FontFamily("Cascadia Mono, Consolas");

        TextBlock Block()
        {
            var b = Text("", "BodyTextBlockStyle");
            b.IsTextSelectionEnabled = true;
            return b;
        }

        // Plain text with image tokens turned into links.
        void AddText(InlineCollection into, string s, bool bold)
        {
            var last = 0;
            foreach (System.Text.RegularExpressions.Match m in Crew.Core.Jira.Adf.ImageTokens.Matches(s))
            {
                if (m.Index > last) AddPlain(into, s[last..m.Index], bold);
                last = m.Index + m.Length;
                var name = m.Groups["name"].Value.Trim();
                var file = name.Length > 0
                    ? attachments.LastOrDefault(a => a.FileName.Equals(name, StringComparison.OrdinalIgnoreCase))
                    : nextUnnamed < unnamed.Count ? unnamed[nextUnnamed++] : null;
                if (name.Length == 0 && file is not null) name = file.FileName;
                var label = "\U0001F5BC " + (name.Length > 0 ? name : "image");
                if (file is null)
                {
                    into.Add(new Run { Text = label, Foreground = Brush("TextFillColorSecondaryBrush") });
                    continue;
                }
                var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None };
                link.Inlines.Add(new Run { Text = label });
                link.Click += async (_, _) =>
                {
                    try { await Images.OpenAttachmentAsync(file); }
                    catch (Exception ex) { _hint.Text = "Couldn't open " + file.FileName + ": " + ex.Message; }
                };
                into.Add(link);
            }
            if (last < s.Length) AddPlain(into, s[last..], bold);
        }

        // Text with web addresses (e.g. a Discord invite) as clickable links.
        void AddPlain(InlineCollection into, string s, bool bold)
        {
            var weight = bold ? FontWeights.SemiBold : FontWeights.Normal;
            var last = 0;
            foreach (System.Text.RegularExpressions.Match u in Markup.WebAddress.Matches(s))
            {
                if (u.Index > last) into.Add(new Run { Text = s[last..u.Index], FontWeight = weight });
                last = u.Index + u.Length;
                if (!Uri.TryCreate(u.Value, UriKind.Absolute, out var uri)) { into.Add(new Run { Text = u.Value, FontWeight = weight }); continue; }
                var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None };
                link.Inlines.Add(new Run { Text = u.Value, FontWeight = weight });
                link.Click += async (_, _) => await OpenLinkAsync(uri);
                into.Add(link);
            }
            if (last < s.Length) into.Add(new Run { Text = s[last..], FontWeight = weight });
        }

        void AddLine(InlineCollection into, string line)
        {
            foreach (var part in Markup.Inlines(line))
            {
                if (part.Kind == Markup.InlineKind.Code)
                    into.Add(new Run { Text = part.Text, FontFamily = mono, Foreground = Brush("AccentTextFillColorPrimaryBrush") });
                else AddText(into, part.Text, part.Kind == Markup.InlineKind.Bold);
            }
        }

        UIElement ListItem(string marker, string item)
        {
            var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(4, 0, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var m = Text(marker, "BodyTextBlockStyle", "TextFillColorSecondaryBrush");
            var body = Block();
            AddLine(body.Inlines, item);
            Grid.SetColumn(body, 1);
            row.Children.Add(m);
            row.Children.Add(body);
            return row;
        }

        foreach (var block in Markup.Parse(text))
        {
            switch (block)
            {
                case Markup.Paragraph p:
                    var tb = Block();
                    for (var i = 0; i < p.Lines.Count; i++)
                    {
                        if (i > 0) tb.Inlines.Add(new LineBreak());
                        AddLine(tb.Inlines, p.Lines[i]);
                    }
                    panel.Children.Add(tb);
                    break;
                case Markup.BulletList l:
                    var bullets = new StackPanel { Spacing = 2 };
                    foreach (var item in l.Items) bullets.Children.Add(ListItem("•", item));
                    panel.Children.Add(bullets);
                    break;
                case Markup.OrderedList l:
                    var numbers = new StackPanel { Spacing = 2 };
                    for (var i = 0; i < l.Items.Count; i++) numbers.Children.Add(ListItem((i + 1) + ".", l.Items[i]));
                    panel.Children.Add(numbers);
                    break;
                case Markup.CodeBlock c:
                    var code = new TextBlock { Text = c.Text, FontFamily = mono, FontSize = 13, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.NoWrap };
                    panel.Children.Add(new Border
                    {
                        Background = Brush("CrewChipBackground"),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(12, 8, 12, 8),
                        Child = new ScrollViewer
                        {
                            Content = code,
                            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                            HorizontalScrollMode = ScrollMode.Auto,
                            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                            VerticalScrollMode = ScrollMode.Disabled,
                        },
                    });
                    break;
            }
        }
        return panel;
    }

    /// <summary>History as a table: When | Who | Field | From → To.</summary>
    private static UIElement HistoryTable(IReadOnlyList<(Crew.Core.Jira.ChangeHistory h, Crew.Core.Jira.ChangeItem x)> items, DateTimeOffset now)
    {
        var g = new Grid { ColumnSpacing = 16, RowSpacing = 0 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });

        void Add(UIElement e, int row, int col)
        {
            Grid.SetRow((FrameworkElement)e, row);
            Grid.SetColumn((FrameworkElement)e, col);
            g.Children.Add(e);
        }
        TextBlock Cell(string t, string? brush = null, bool bold = false) => new()
        {
            Text = t,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Brush(brush ?? "TextFillColorPrimaryBrush"),
            Margin = new Thickness(0, 6, 0, 6),
        };

        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] heads = ["When", "Who", "Field", "Change"];
        for (var c = 0; c < heads.Length; c++) Add(Cell(heads[c], "TextFillColorTertiaryBrush"), 0, c);

        for (var i = 0; i < items.Count; i++)
        {
            var (h, x) = items[i];
            var row = i + 1;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            // Row divider
            var line = new Border { Height = 1, Background = Brush("CrewDivider"), VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumnSpan(line, 4);
            Add(line, row, 0);
            Add(Cell(BoardView.Ago(h.Created, now), "TextFillColorSecondaryBrush"), row, 0);
            Add(Cell(h.Author is { } who ? Names.Short(who.DisplayName) : "Jira"), row, 1);
            Add(Cell(char.ToUpperInvariant(x.Field[0]) + x.Field[1..], "TextFillColorSecondaryBrush"), row, 2);
            var change = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            var person = x.Field.Equals("assignee", StringComparison.OrdinalIgnoreCase);
            string Value(string? v) => v is null ? "none" : person ? Names.Short(v) : v;
            change.Children.Add(Cell(Value(x.FromText), "TextFillColorSecondaryBrush"));
            change.Children.Add(new FontIcon { Glyph = "\uE72A", FontSize = 11, Foreground = Brush("TextFillColorTertiaryBrush") });
            change.Children.Add(Cell(Value(x.ToText), null, bold: true));
            Add(change, row, 3);
        }
        return g;
    }

    /// <summary>What the repos say: a one-line verdict, then branches and the latest commits naming the issue.</summary>
    private static UIElement GitView(Crew.Core.Git.GitFacts g)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Text("Git", "SubtitleTextBlockStyle"));
        if (!g.Any)
        {
            panel.Children.Add(Text($"No branch or commit mentions {g.IssueKey}.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
            foreach (var e in g.Errors) panel.Children.Add(Text(e, "CaptionTextBlockStyle", "SystemFillColorCautionBrush"));
            return panel;
        }
        var merged = g.Commits.Any(c => c.OnMain) || g.Branches.Any(b => b.Merged);
        var head = Text(g.Headline(), "BodyStrongTextBlockStyle");
        if (merged) head.Foreground = Theme.B(Theme.Current.Success);
        panel.Children.Add(head);
        var now = DateTimeOffset.UtcNow;
        foreach (var b in g.Branches.OrderByDescending(b => b.LastCommit))
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = Style("BodyTextBlockStyle") };
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = b.Name, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas") });
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"  {b.Repo} · {(b.Merged ? "merged" : "not merged")} · last commit {Crew.Core.Board.BoardView.Ago(b.LastCommit, now)}", Foreground = Brush("TextFillColorSecondaryBrush") });
            panel.Children.Add(line);
        }
        foreach (var c in g.Commits.OrderByDescending(c => c.At).Take(5))
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = Style("CaptionTextBlockStyle"), Foreground = Brush("TextFillColorSecondaryBrush") };
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = c.Hash[..Math.Min(8, c.Hash.Length)] + "  ", FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas") });
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"{c.Subject} · {Names.Short(c.Author)} · {Crew.Core.Board.BoardView.Ago(c.At, now)}{(c.OnMain ? " · on main" : "")}" });
            panel.Children.Add(line);
        }
        return panel;
    }

    /// <summary>The description being edited (kept across reloads of the facts), with the images pasted into it.</summary>
    private (string Text, List<UploadFile> Images)? _editing;

    /// <summary>Description card: the formatted text with an Edit button, or the editor while editing.</summary>
    private Border DescriptionCard(IssueDetail i, IReadOnlyList<JiraAttachment> unnamed)
    {
        var body = new StackPanel { Spacing = 8 };
        var card = Card(body);
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Text("Description", "SubtitleTextBlockStyle"));
        body.Children.Add(header);

        if (_editing is not { } editing)
        {
            var edit = IconButton("", "Edit description");
            Grid.SetColumn(edit, 1);
            header.Children.Add(edit);
            // Images pasted in Jira have no name; the editor names them so they stay where they are when saved.
            var n = 0;
            var text = Crew.Core.Jira.Adf.ImageTokens.Replace(i.Description, m =>
                m.Groups["name"].Value.Trim().Length > 0 || n >= unnamed.Count ? m.Value : Crew.Core.Jira.Adf.ImageToken(unnamed[n++].FileName));
            edit.Click += (_, _) =>
            {
                // TextBox lines end in "\r"; "\n" (or "\r\n") from Jira would show doubled or broken lines.
                _editing = (text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\n', '\r'), []);
                ReplaceCard(card, DescriptionCard(i, unnamed));
            };
            body.Children.Add(i.Description.Length == 0
                ? Text("No description.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush")
                : FormattedText(i.Description, i.Attachments ?? [], unnamed));
            return card;
        }

        var box = new TextBox
        {
            PlaceholderText = "Describe the work. Paste or drop screenshots to add them.",
            AcceptsReturn = true, // before Text: a single-line TextBox keeps only the first line of what it's given
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 140,
            MaxHeight = 480,
            Padding = new Thickness(10, 7, 10, 7),
        };
        box.Text = editing.Text;
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ActionControls.Calm(box);
        box.TextChanged += (_, _) => _editing = (box.Text, editing.Images);
        var error = Text("", "CaptionTextBlockStyle", "SystemFillColorCriticalBrush");
        error.Visibility = Visibility.Collapsed;
        void ShowError(string s) { error.Text = s; error.Visibility = s.Length == 0 ? Visibility.Collapsed : Visibility.Visible; }

        // A pasted or dropped image goes in at the caret as "[image: name]" and is uploaded on save.
        void InsertImages(IReadOnlyList<UploadFile> files)
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var tokens = new List<string>();
            foreach (var f in files)
            {
                var named = f with { FileName = CommentService.UploadName(f.FileName, stamp, editing.Images.Count) };
                editing.Images.Add(named);
                tokens.Add(Crew.Core.Jira.Adf.ImageToken(named.FileName));
            }
            var insert = string.Join("\n", tokens);
            var at = box.SelectionStart;
            box.SelectedText = insert;
            box.SelectionStart = at + insert.Length;
            box.SelectionLength = 0;
        }
        box.Paste += async (_, e) =>
        {
            e.Handled = true;
            try
            {
                var (pasted, plain) = await Images.ReadPasteAsync(Windows.ApplicationModel.DataTransfer.Clipboard.GetContent());
                if (pasted.Count > 0) { InsertImages(pasted); return; }
                if (string.IsNullOrEmpty(plain)) return;
                var at = box.SelectionStart;
                box.SelectedText = plain;
                box.SelectionStart = at + plain.Length;
                box.SelectionLength = 0;
            }
            catch (Exception ex) { ShowError("Couldn't paste: " + ex.Message); }
        };
        ActionControls.AcceptImageDrops(card, InsertImages, ShowError);

        var save = CrewButton("", "Save", primary: true);
        var cancel = CrewButton("", "Cancel", text: true);
        cancel.Click += (_, _) =>
        {
            _editing = null;
            ReplaceCard(card, DescriptionCard(i, unnamed));
        };
        save.Click += async (_, _) =>
        {
            save.IsEnabled = cancel.IsEnabled = box.IsEnabled = false;
            ShowError("");
            try
            {
                var names = (i.Attachments ?? []).Select(a => a.FileName).ToList();
                await _host.SaveDescriptionAsync(_key, box.Text, names, editing.Images, CancellationToken.None);
                _editing = null;
                _hint.Text = "✓ Description saved.";
                await LoadAsync(analyze: false);
            }
            catch (Exception ex)
            {
                ShowError("Couldn't save: " + (ex is HttpRequestException ? "can't reach Jira. " : "") + ex.Message);
                save.IsEnabled = cancel.IsEnabled = box.IsEnabled = true;
            }
        };
        body.Children.Add(box);
        body.Children.Add(LinksUnder(box));
        body.Children.Add(Text("**bold**, `code`, - lists, 1. lists and ```code blocks``` become Jira formatting. Headings and tables are saved as plain text.",
            "CaptionTextBlockStyle", "TextFillColorTertiaryBrush"));
        body.Children.Add(error);
        // AI: improve what's typed, or write a description from the title and comments when the box is empty.
        var ai = CrewButton("", "Improve", text: true);
        void SetAiLabel() => ((TextBlock)((StackPanel)ai.Content).Children[1]).Text = box.Text.Trim().Length == 0 ? "WRITE" : "IMPROVE";
        ai.Click += async (_, _) =>
        {
            save.IsEnabled = cancel.IsEnabled = ai.IsEnabled = box.IsEnabled = false;
            ShowError("");
            var content = ai.Content;
            ai.Content = Bone(90, 16, 4); // skeleton while the AI writes
            try
            {
                var r = await _host.WriteDescriptionAsync(_key, box.Text, CancellationToken.None);
                if (r.Text is { } written)
                {
                    box.Text = Handles.Tag(written, _host.Settings.Team).Replace("\r\n", "\n").Replace('\n', '\r');
                    box.SelectionStart = box.Text.Length;
                }
                else ShowError("AI couldn't write it: " + r.Error);
            }
            catch (Exception ex) { ShowError("AI couldn't write it: " + ex.Message); }
            finally
            {
                ai.Content = content;
                SetAiLabel();
                save.IsEnabled = cancel.IsEnabled = ai.IsEnabled = box.IsEnabled = true;
            }
        };
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { save, ai, cancel } });
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectionStart = box.Text.Length; };
        return card;
    }

    private void ReplaceCard(Border old, Border replacement)
    {
        var at = _facts.Children.IndexOf(old);
        if (at < 0) return;
        _facts.Children[at] = replacement;
    }

    private void RenderFacts(IssueContext ctx)
    {
        var i = ctx.Issue;
        var now = DateTimeOffset.UtcNow;
        _title.Text = i.Summary;
        // The one hover hint the lead asked for: long titles are cut with "…", so hovering shows the whole title.
        ToolTipService.SetToolTip(_title, i.Summary);
        TitleChanged?.Invoke(i.Summary);
        var parts = new List<string> { i.Type ?? "Issue", i.Status + " for " + BoardView.FormatDuration(now - (i.StatusCategoryChanged ?? i.Updated)) };
        if (i.Priority is { } p) parts.Add(p + " priority");
        parts.Add(i.Assignee is null ? "unassigned" : "assigned to " + i.Assignee.DisplayName);
        parts.Add("updated " + BoardView.Ago(i.Updated, now));
        _meta.Text = string.Join(" · ", parts);

        _facts.Children.Clear();
        var unnamed = UnnamedImages(i);
        _facts.Children.Add(DescriptionCard(i, unnamed.TryGetValue(i.Description, out var d0) ? d0 : []));
        if (ctx.Git is { } git) _facts.Children.Add(Card(GitView(git)));

        var comments = new StackPanel { Spacing = 12 };
        comments.Children.Add(Text(i.CommentTotal > i.Comments.Count ? $"Comments (latest {i.Comments.Count} of {i.CommentTotal})" : "Comments", "SubtitleTextBlockStyle"));
        if (i.Comments.Count == 0) comments.Children.Add(Text("No comments.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        foreach (var c in i.Comments.OrderByDescending(c => c.Created).Take(15))
        {
            var body = FormattedText(c.Text, i.Attachments ?? [], unnamed.TryGetValue(c, out var u) ? u : []);
            comments.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children = { Text($"{c.Author?.DisplayName ?? "Someone"} · {BoardView.Ago(c.Created, now)}", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"), body },
            });
        }
        _facts.Children.Add(Card(comments));

        var history = new StackPanel { Spacing = 6 };
        history.Children.Add(Text("History", "SubtitleTextBlockStyle"));
        var items = ctx.History
            .SelectMany(h => h.Items.Where(x => x.Field.ToLowerInvariant() is "status" or "assignee" or "priority" or "resolution").Select(x => (h, x)))
            .OrderByDescending(p => p.h.Created).Take(25).ToList();
        if (items.Count == 0) history.Children.Add(Text("No status or assignee changes.", "BodyTextBlockStyle", "TextFillColorTertiaryBrush"));
        else history.Children.Add(HistoryTable(items.Select(p => (p.h, p.x)).ToList(), now));
        _facts.Children.Add(Card(history));
    }
}
