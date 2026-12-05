using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// "@bug @sam \"what's broken\"" → AI drafts the issue → editable preview → Create in Jira.
/// Typing @ suggests issue types and team members.
/// </summary>
public sealed class QuickIssuePanel
{
    private readonly AppHost _host = AppHost.Instance;
    private readonly AutoSuggestBox _box = new()
    {
        PlaceholderText = "@task @sam @3days what to do · Enter to draft",
        UpdateTextOnSelect = false,
        QueryIcon = new SymbolIcon(Symbol.Send),
    };
    private readonly StackPanel _skeleton = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly TextBlock _message = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
    /// <summary>
    /// The created issue's key after "Created task · ": a button, not a Hyperlink inside the text. A clicked Hyperlink
    /// kept keyboard focus inside the hidden Crew page, and WinUI crashed ("The parameter is incorrect") on the way back.
    /// </summary>
    private readonly HyperlinkButton _created = new()
    {
        Padding = new Thickness(0),
        MinHeight = 0,
        FontSize = 12,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };
    private string? _createdKey;
    private readonly StackPanel _preview = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly GridPicker _type = new();
    private readonly PeoplePicker _assignee = new(pickGroups: false);
    private readonly TextBox _summary = new() { Header = "Title", MaxLength = Crew.Core.Issues.QuickIssueService.SummaryMax };
    private readonly TextBox _description = new() { Header = "Description", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 110, MaxHeight = 260 };
    private readonly TextBlock _draftedBy = Text("", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");
    private readonly Button _create = CrewButton("\uE710", "Create", primary: true);
    private List<MentionSuggestion> _suggestions = [];
    private IssueDraft? _draft;
    private readonly PlanPicker _plan = new();
    /// <summary>The issue it belongs to, with the most alike open issue suggested from the title and description.</summary>
    private readonly ParentPicker _parent = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _suggestSoon;
    private UIElement _planRoot = null!;

    public QuickIssuePanel()
    {
        _box.TextChanged += OnTextChanged;
        _box.QuerySubmitted += async (_, e) =>
        {
            if (e.ChosenSuggestion is string label) Insert(label);
            else await DraftAsync();
        };
        _box.GotFocus += (_, _) => { if (_box.Text.Length == 0) OnTextChanged(_box, null); };
        // Tab completes the @word being typed with the first suggestion (@b + Tab → @bug).
        _box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Tab) return;
            if (TokenAtCaret() is not { Token: var token } || !token.StartsWith('@')) return;
            var first = Suggest(token[1..]).FirstOrDefault();
            if (first is null) return;
            _suggestions = [first];
            Insert(first.Label);
            e.Handled = true;
        };

        _type.Set(Handles.Types.Select(t => (t, Cap(t), Glyphs.Type(t))).ToList(), Handles.Types[0]);

        var cancel = CrewButton("\uE711", "Cancel", text: true);
        cancel.Click += (_, _) => Reset(keepText: true);
        _create.Click += async (_, _) => await CreateAsync();

        static UIElement Labeled(string label, UIElement picker) => new StackPanel { Spacing = 6, Children = { Text(label), picker } };
        var pickers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Labeled("Type", _type.Root), Labeled("Assignee", _assignee.Root) } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _create, cancel } };
        _preview.Children.Add(pickers);
        _preview.Children.Add(Labeled("Parent", _parent.Root));
        _preview.Children.Add(_summary);
        _preview.Children.Add(_description);
        _preview.Children.Add(_attached);
        _preview.Children.Add(LinksUnder(_description));
        _description.PlaceholderText = "Paste or drop screenshots here to attach them.";
        // Screenshots, image files and image paths (ClipVault, Win+V) attach; other text is inserted at the caret.
        _description.Paste += async (_, e) =>
        {
            e.Handled = true;
            try
            {
                var (pasted, plain) = await Images.ReadPasteAsync(Windows.ApplicationModel.DataTransfer.Clipboard.GetContent());
                if (pasted.Count > 0) { AddImages(pasted); return; }
                if (string.IsNullOrEmpty(plain)) return;
                PasteText(_description, plain, AddImages); // a long paste can become an attached file
            }
            catch (Exception ex) { Error("Couldn't paste: " + ex.Message); }
        };
        // The suggested parent follows the title and description, a moment after typing stops.
        void SuggestSoon()
        {
            if (_draft is null) return;
            _suggestSoon ??= CreateSuggestTimer();
            _suggestSoon.Stop();
            _suggestSoon.Start();
        }
        _summary.TextChanged += (_, _) => SuggestSoon();
        _description.TextChanged += (_, _) => SuggestSoon();
        _planRoot = _plan.Root;
        _preview.Children.Add(_planRoot);
        _assignee.Changed += _ => UpdatePlan();
        _preview.Children.Add(_draftedBy);
        _preview.Children.Add(buttons);

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Text("New issue", "SubtitleTextBlockStyle"));

        var status = new StackPanel { Orientation = Orientation.Horizontal, Children = { _message, _created } };
        _created.Click += (_, _) => { if (_createdKey is { } k) App.OpenIssue(k); };
        // Any other message (a new draft, an error, working…) replaces the "Created" line and its key.
        _message.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => _created.Visibility = Visibility.Collapsed);
        var card = Card(new StackPanel { Spacing = 10, Children = { header, _box, status, _skeleton, _preview } });
        ActionControls.AcceptImageDrops(card, files => { if (_draft is not null) AddImages(files); }, Error);
        Root = card;
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateSuggestTimer()
    {
        var t = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(400);
        t.IsRepeating = false;
        t.Tick += (_, _) => _parent.For(_summary.Text + "\n" + _description.Text);
        return t;
    }

    private readonly List<UploadFile> _images = [];
    private readonly StackPanel _attached = new() { Spacing = 2, Visibility = Visibility.Collapsed };

    private void AddImages(IReadOnlyList<UploadFile> files)
    {
        _images.AddRange(files);
        RenderImages();
    }

    /// <summary>Attached images under the description: click a name to open it, × to remove it.</summary>
    private void RenderImages()
    {
        _attached.Children.Clear();
        _attached.Visibility = _images.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var img in _images)
        {
            var open = new HyperlinkButton
            {
                Padding = new Thickness(0),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new FontIcon { Glyph = "", FontSize = 12 },
                        new TextBlock { Text = img.FileName, FontSize = 12 },
                    },
                },
            };
            open.Click += async (_, _) =>
            {
                try { await Images.OpenAsync(img.FileName, img.Data); }
                catch (Exception ex) { Error("Couldn't open the image: " + ex.Message); }
            };
            var remove = IconButton("", "Remove " + img.FileName);
            remove.Width = remove.Height = 24;
            ((FontIcon)remove.Content).FontSize = 10;
            remove.Click += (_, _) => { _images.Remove(img); RenderImages(); };
            _attached.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { open, remove } });
        }
    }

    public UIElement Root { get; }

    /// <summary>Puts text in the box (e.g. "@task @tom \"") and focuses it at the end.</summary>
    public void Prefill(string text)
    {
        Reset(keepText: false);
        _box.Text = text;
        MoveCaretToEnd();
    }

    /// <summary>A widget's open bug report (crew.reportBug), waiting for Create or for the user to drop it.</summary>
    private TaskCompletionSource<CreatedIssue?>? _report;

    /// <summary>
    /// A widget's bug (crew.reportBug) in the preview as written, no AI draft, with its files attached. Ends with the
    /// created issue, or null when the user cancels, drafts another issue, or another report takes its place.
    /// </summary>
    /// <param name="from">The widget's name, shown under the preview.</param>
    public Task<CreatedIssue?> ShowReport(IssueDraft draft, IReadOnlyList<UploadFile> files, string from)
    {
        Reset(keepText: false);
        ShowPreview(draft, from);
        AddImages(files);
        _report = new TaskCompletionSource<CreatedIssue?>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _report.Task;
    }

    /// <summary>Drops an open report (its widget gets null): the window is going away.</summary>
    public void Abandon() => Settle(null);

    private void Settle(CreatedIssue? created)
    {
        var report = _report;
        _report = null;
        report?.TrySetResult(created);
    }

    private void OnTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs? e)
    {
        if (e is not null && e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        if (e is not null && _showingError) { _message.Text = ""; _showingError = false; } // an old error no longer applies
        var token = TokenAtCaret()?.Token;
        if (token is null || !token.StartsWith('@'))
        {
            sender.ItemsSource = null;
            sender.IsSuggestionListOpen = false;
            return;
        }
        _suggestions = Suggest(token[1..]);
        sender.ItemsSource = _suggestions.Select(s => s.Label).ToList();
        sender.IsSuggestionListOpen = _suggestions.Count > 0;
    }

    /// <summary>Replaces the @word being typed with the chosen @handle.</summary>
    private void Insert(string label)
    {
        var s = _suggestions.FirstOrDefault(x => x.Label == label);
        if (s is null) return;
        var text = _box.Text;
        var at = TokenAtCaret() ?? (text.Length, text.Length, "");
        // Replace the whole word under the caret (also the part after it), keep one space after.
        var end = at.End;
        var after = text[end..];
        var insert = "@" + s.Handle + (after.StartsWith(' ') ? "" : " ");
        _box.Text = text[..at.Start] + insert + after;
        _box.IsSuggestionListOpen = false;
        var caret = at.Start + insert.Length + (after.StartsWith(' ') ? 1 : 0);
        if (Find<TextBox>(_box) is { } inner)
        {
            inner.Focus(FocusState.Programmatic);
            inner.SelectionStart = Math.Min(caret, inner.Text.Length);
        }
        _caret = caret;
    }

    /// <summary>Caret position in the box, kept from the last edit (clicking a suggestion moves focus away).</summary>
    private int _caret;

    /// <summary>The word the caret is in or just after: its span and the part before the caret.</summary>
    private static readonly char[] Space = [' ', '\t', '\n', '\r'];

    private (int Start, int End, string Token)? TokenAtCaret()
    {
        var text = _box.Text;
        if (Find<TextBox>(_box) is { FocusState: not FocusState.Unfocused } inner) _caret = inner.SelectionStart;
        var caret = Math.Clamp(_caret, 0, text.Length);
        if (caret == 0 || char.IsWhiteSpace(text[caret - 1])) return null;
        var start = text.LastIndexOfAny(Space, caret - 1) + 1;
        var end = text.IndexOfAny(Space, caret);
        if (end < 0) end = text.Length;
        return (start, end, text[start..caret]);
    }

    private void MoveCaretToEnd()
    {
        if (Find<TextBox>(_box) is { } inner)
        {
            inner.Focus(FocusState.Programmatic);
            inner.SelectionStart = inner.Text.Length;
        }
    }

    private async Task DraftAsync()
    {
        if (!_host.IsConfigured) { Error("Connect Crew to Jira first (Settings)."); return; }
        Busy(true, "Drafting with AI…");
        try
        {
            var channels = _host.Settings.DiscordChannels;
            var invites = CommentService.Invited(_box.Text, channels);
            var (draft, error) = await _host.DraftIssueAsync(CommentService.ExpandBranches(CommentService.WithoutInvites(_box.Text, channels), _host.Settings.BaseBranches), CancellationToken.None);
            if (draft is null) { Error(error ?? "Couldn't read that."); return; }
            if (invites.Count > 0)
                draft = draft with { Description = (draft.Description.TrimEnd() + "\n\n" + CommentService.InviteLines(invites)).TrimStart() };
            ShowPreview(draft);
            _message.Text = "";
        }
        catch (Exception ex) { Error(ex.Message); }
        finally { Busy(false); }
    }

    /// <summary>Types, people, the Discord channels (@discord adds the meet link to the description), then branches.</summary>
    private List<MentionSuggestion> Suggest(string partial) =>
        Handles.Suggest(partial, _host.Settings.Team)
            .Concat(_host.Settings.DiscordChannels.Where(c => c.Handle.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                .Select(c => new MentionSuggestion(c.Handle, $"@{c.Handle} · add the {c.Name} link", true)))
            .Concat(MentionPopup.BranchSuggestions(partial, _host.Settings.BaseBranches))
            .ToList();

    /// <param name="from">A widget's bug report: its name. Its title may be as long as Jira's, not a drafted title's.</param>
    private void ShowPreview(IssueDraft d, string? from = null)
    {
        Settle(null); // a new draft replaces a widget's report
        _draft = d;
        _summary.MaxLength = from is null ? QuickIssueService.SummaryMax : QuickIssueService.CreateMax;
        _type.Set(Handles.Types.Select(t => (t, Cap(t), Glyphs.Type(t))).ToList(), d.Type);
        // Unassigned, you ("@me") when you aren't in the team list, then the team.
        List<(string Tag, string Label)> fixedChoices = [("", "Unassigned")];
        if (_host.Settings.Me() is { } me && _host.Settings.Team.All(m => m.AccountId != me.AccountId))
            fixedChoices.Add((me.AccountId, me.DisplayName + " (me)"));
        _assignee.Set(fixedChoices, _host.Settings.Team, d.Assignee?.AccountId ?? "");
        _summary.Text = d.Summary;
        _description.Text = d.Description;
        _draftedBy.Text = from is not null
            ? $"From {from}. Edit anything, then create in {d.ProjectKey}{(d.Labels is { Count: > 0 } labels ? " with the labels " + string.Join(", ", labels) : "")}."
            : d.DraftedBy is null
            ? $"AI unavailable: using your text as written. Will be created in {d.ProjectKey}."
            : $"Written by {d.DraftedBy} from your note. Edit anything, then create in {d.ProjectKey}.";
        _plan.Set(d.Points, d.Days is { } n ? DateOnly.FromDateTime(DateTime.Today).AddDays(n) : null);
        _parent.Reset();
        _parent.For(d.Summary + "\n" + d.Description);
        _ = _parent.LoadAsync();
        UpdatePlan();
        _preview.Visibility = Visibility.Visible;
    }

    /// <summary>Tier and due date apply when the issue is handed to someone.</summary>
    private void UpdatePlan() =>
        _planRoot.Visibility = ChosenAssignee() is not null ? Visibility.Visible : Visibility.Collapsed;

    private TeamMember? ChosenAssignee()
    {
        var id = _assignee.Selected;
        if (id.Length == 0) return null;
        return _host.Settings.Team.FirstOrDefault(m => m.AccountId == id)
            ?? (_host.Settings.Me() is { } me && me.AccountId == id ? me : null);
    }

    private async Task CreateAsync()
    {
        if (_draft is null) return;
        var edited = _draft with
        {
            Type = _type.Selected,
            Assignee = ChosenAssignee(),
            Summary = _summary.Text.Trim(),
            Description = _description.Text.Trim(),
            Parent = _parent.Selected.Length > 0 ? _parent.Selected : null,
        };
        if (edited.Summary.Length == 0) { Error("Add a title."); return; }
        Crew.Core.Issues.TaskPlan? plan = null;
        if (edited.Assignee is not null)
        {
            if (_plan.Problem is { } problem) { Error(problem); return; }
            plan = _plan.Plan;
        }

        _create.IsEnabled = false;
        Busy(true, "Creating in Jira…");
        try
        {
            var created = await _host.CreateIssueAsync(edited, CancellationToken.None, plan, _images.ToList());
            Settle(created);
            Reset(keepText: false);
            // One line of caption text, then the key: a link that opens the issue in a Crew tab.
            _message.Foreground = Brush("TextFillColorSecondaryBrush");
            _message.Text = $"Created {Cap(edited.Type).ToLowerInvariant()}{(edited.Assignee is null ? "" : " for " + edited.Assignee.DisplayName)} · ";
            _createdKey = created.Key;
            _created.Content = created.Key;
            _created.Visibility = Visibility.Visible;
        }
        catch (JiraException ex) { Error(ex.Message); }
        catch (HttpRequestException ex) { Error("Can't reach Jira: " + ex.Message); }
        finally
        {
            _create.IsEnabled = true;
            Busy(false);
        }
    }

    private void Reset(bool keepText)
    {
        Settle(null);
        _draft = null;
        _images.Clear();
        RenderImages();
        _preview.Visibility = Visibility.Collapsed;
        if (!keepText) _box.Text = "";
        _message.Text = "";
    }

    private void Busy(bool on, string? text = null)
    {
        // Skeleton of the preview (type, assignee, summary, description) while working.
        if (_skeleton.Children.Count == 0)
        {
            _skeleton.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Bone(120, 32, 6), Bone(220, 32, 6) } });
            _skeleton.Children.Add(Bone(0, 32, 6));
            _skeleton.Children.Add(Bone(0, 96, 6));
        }
        _skeleton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on) _preview.Visibility = Visibility.Collapsed;
        if (!on && _draft is not null) _preview.Visibility = Visibility.Visible;
        _box.IsEnabled = !on;
        if (text != null)
        {
            _message.Foreground = Brush("TextFillColorSecondaryBrush");
            _message.Text = text;
        }
    }

    private bool _showingError;

    private void Error(string text)
    {
        _showingError = true;
        _message.Foreground = Brush("SystemFillColorCriticalBrush");
        _message.Text = text;
    }

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) return t;
            if (Find<T>(child) is { } found) return found;
        }
        return null;
    }
}
