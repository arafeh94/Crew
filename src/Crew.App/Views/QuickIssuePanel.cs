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
        PlaceholderText = "@task @sam @5 @3days \"what to do\"   ·   type @ for people, types, tier (@5) and days (@3days), Enter to draft",
        UpdateTextOnSelect = false,
        QueryIcon = new SymbolIcon(Symbol.Send),
    };
    private readonly StackPanel _skeleton = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly TextBlock _message = Text("", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
    private readonly HyperlinkButton _createdLink = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(0) };
    private readonly StackPanel _preview = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly ComboBox _type = new() { Header = "Type", MinWidth = 120 };
    private readonly ComboBox _assignee = new() { Header = "Assignee", MinWidth = 220 };
    private readonly TextBox _summary = new() { Header = "Summary" };
    private readonly TextBox _description = new() { Header = "Description", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 110, MaxHeight = 260 };
    private readonly TextBlock _draftedBy = Text("", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");
    private readonly Button _create = CrewButton("\uE710", "Create", primary: true);
    private List<MentionSuggestion> _suggestions = [];
    private IssueDraft? _draft;
    private readonly PlanPicker _plan = new();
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
            var first = Handles.Suggest(token[1..], _host.Settings.Team).FirstOrDefault();
            if (first is null) return;
            _suggestions = [first];
            Insert(first.Label);
            e.Handled = true;
        };

        foreach (var t in Handles.Types) _type.Items.Add(new ComboBoxItem { Content = Cap(t), Tag = t });

        var cancel = CrewButton("\uE711", "Cancel", text: true);
        cancel.Click += (_, _) => Reset(keepText: true);
        _create.Click += async (_, _) => await CreateAsync();

        var pickers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _type, _assignee } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _create, cancel } };
        _preview.Children.Add(pickers);
        _preview.Children.Add(_summary);
        _preview.Children.Add(_description);
        _planRoot = _plan.Root;
        _preview.Children.Add(_planRoot);
        _assignee.SelectionChanged += (_, _) => UpdatePlan();
        _preview.Children.Add(_draftedBy);
        _preview.Children.Add(buttons);

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Text("New issue", "SubtitleTextBlockStyle"));

        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _message, _createdLink } };
        Root = Card(new StackPanel { Spacing = 10, Children = { header, _box, status, _skeleton, _preview } });
    }

    public UIElement Root { get; }

    /// <summary>Puts text in the box (e.g. "@task @tom \"") and focuses it at the end.</summary>
    public void Prefill(string text)
    {
        Reset(keepText: false);
        _box.Text = text;
        MoveCaretToEnd();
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
        _suggestions = Handles.Suggest(token[1..], _host.Settings.Team).ToList();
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
        _createdLink.Visibility = Visibility.Collapsed;
        if (!_host.IsConfigured) { Error("Connect Crew to Jira first (Settings)."); return; }
        Busy(true, "Drafting with AI…");
        try
        {
            var (draft, error) = await _host.DraftIssueAsync(_box.Text, CancellationToken.None);
            if (draft is null) { Error(error ?? "Couldn't read that."); return; }
            ShowPreview(draft);
            _message.Text = "";
        }
        catch (Exception ex) { Error(ex.Message); }
        finally { Busy(false); }
    }

    private void ShowPreview(IssueDraft d)
    {
        _draft = d;
        _type.SelectedItem = _type.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == d.Type) ?? _type.Items[0];
        _assignee.Items.Clear();
        _assignee.Items.Add(new ComboBoxItem { Content = "Unassigned", Tag = null });
        foreach (var m in _host.Settings.Team) _assignee.Items.Add(new ComboBoxItem { Content = m.DisplayName, Tag = m });
        _assignee.SelectedItem = _assignee.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Tag is TeamMember m && m.AccountId == d.Assignee?.AccountId) ?? _assignee.Items[0];
        _summary.Text = d.Summary;
        _description.Text = d.Description;
        _draftedBy.Text = d.DraftedBy is null
            ? $"AI unavailable: using your text as written. Will be created in {d.ProjectKey}."
            : $"Written by {d.DraftedBy} from your note. Edit anything, then create in {d.ProjectKey}.";
        _plan.Set(d.Points, d.Days is { } n ? DateOnly.FromDateTime(DateTime.Today).AddDays(n) : null);
        UpdatePlan();
        _preview.Visibility = Visibility.Visible;
    }

    /// <summary>Tier and due date apply when the issue is handed to someone.</summary>
    private void UpdatePlan() =>
        _planRoot.Visibility = (_assignee.SelectedItem as ComboBoxItem)?.Tag is TeamMember ? Visibility.Visible : Visibility.Collapsed;

    private async Task CreateAsync()
    {
        if (_draft is null) return;
        var edited = _draft with
        {
            Type = (string)((ComboBoxItem)_type.SelectedItem).Tag,
            Assignee = (_assignee.SelectedItem as ComboBoxItem)?.Tag as TeamMember,
            Summary = _summary.Text.Trim(),
            Description = _description.Text.Trim(),
        };
        if (edited.Summary.Length == 0) { Error("Add a summary."); return; }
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
            var created = await _host.CreateIssueAsync(edited, CancellationToken.None, plan);
            Reset(keepText: false);
            _message.Foreground = Brush("SystemFillColorSuccessBrush");
            _message.Text = $"Created {Cap(edited.Type).ToLowerInvariant()}{(edited.Assignee is null ? "" : " for " + edited.Assignee.DisplayName)}:";
            _createdLink.Content = created.Key;
            _createdLink.NavigateUri = new Uri(created.Url);
            _createdLink.Visibility = Visibility.Visible;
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
        _draft = null;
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
