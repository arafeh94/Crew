using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>One AI-chosen action, normalised for the UI (from an action card or the issue tab).</summary>
public record ActionSpec(string Type, string Label, string? Reason, string? Comment, string? Transition, TeamMember? Assignee);

/// <summary>
/// Renders an action as a small card: icon + title + type tag, the reason, then the input (if any) and a
/// one-word right-aligned button. Nothing runs until the lead clicks; errors show under the card.
/// </summary>
public static class ActionControls
{
    /// <param name="issueKey">The issue (null for person cards).</param>
    /// <param name="person">The card's person (for assign_work / new_task).</param>
    /// <param name="onDone">Called with a short message after the action succeeded.</param>
    /// <param name="newTaskFor">Fills the New issue box.</param>
    /// <param name="primary">The first (recommended) action gets the blue button.</param>
    /// <param name="bare">
    /// Just the controls, without the card or its title row: for a place that already has its own card and
    /// heading (the issue's comment box), so it isn't a card inside a card.
    /// </param>
    /// <param name="edit">The comment box only: lets its page load one of your posted comments into it to edit.</param>
    public static UIElement Build(ActionSpec a, string? issueKey, TeamMember? person, Action<string> onDone, Action<string, TeamMember?>? newTaskFor, bool primary, bool bare = false,
        CommentEdit? edit = null)
    {
        var host = AppHost.Instance;
        var (glyph, tag, verb) = Look(a.Type);

        var status = Text("", "CaptionTextBlockStyle", "SystemFillColorCriticalBrush");
        status.Visibility = Visibility.Collapsed;
        void ShowError(string message)
        {
            status.Text = message;
            status.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }
        var busy = new Border { Width = 0, Visibility = Visibility.Collapsed }; // layout slot kept; loading shows inside the button

        var button = CrewButton(glyph, verb, primary);

        async Task Run(Func<Task<string>> work)
        {
            button.IsEnabled = false;
            var label = button.Content;
            button.Content = Bone(40, 10, 5); // skeleton while the action runs
            ShowError("");
            try { onDone(await work()); }
            catch (JiraException ex) { ShowError(ex.Message); }
            catch (HttpRequestException ex) { ShowError("Can't reach Jira: " + ex.Message); }
            catch (Exception ex) { ShowError(ex.Message); }
            finally
            {
                button.IsEnabled = true;
                button.Content = label;
            }
        }

        // Header: icon, title, type tag
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Brush("TextFillColorSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center };
        var title = Highlighted(a.Label, "BodyStrongTextBlockStyle");
        title.VerticalAlignment = VerticalAlignment.Center;
        var typeTag = new Border
        {
            Background = Brush("CrewChipBackground"),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = tag, FontSize = 11, Foreground = Brush("CrewChipForeground") },
        };
        Grid.SetColumn(title, 1);
        Grid.SetColumn(typeTag, 2);
        header.Children.Add(icon);
        header.Children.Add(title);
        header.Children.Add(typeTag);

        var body = new StackPanel { Spacing = 10 };
        if (!bare) body.Children.Add(header);
        if (!string.IsNullOrWhiteSpace(a.Reason))
        {
            var reason = Highlighted(a.Reason, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
            reason.Margin = new Thickness(24, -4, 0, 0);
            body.Children.Add(reason);
        }

        // Footer: something on the left (chips / note), busy + button on the right.
        UIElement? footerLeft;
        Button? aiButton = null; // comment cards only, just before Send
        Button? attachButton = null; // comment cards only, before the AI button
        Button? cancelEdit = null; // the comment box while it edits a posted comment, right before Save
        Action<IReadOnlyList<UploadFile>>? addImages = null; // comment cards: images dropped on the card

        switch (a.Type)
        {
            // A suggested comment: one click, like every other suggestion. The card shows what it will say; the issue's
            // own comment box (bare) keeps the editor for writing one.
            case SupportedActions.Comment when issueKey is not null && !bare && !string.IsNullOrWhiteSpace(a.Comment):
            {
                var says = Handles.Tag(a.Comment, host.Settings.Team).Trim(); // AI writes "@Full Name": a real tag
                var preview = Text(says, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
                preview.TextWrapping = TextWrapping.Wrap;
                preview.MaxLines = 2;
                preview.TextTrimming = TextTrimming.CharacterEllipsis;
                button.Click += async (_, _) => await Run(async () =>
                {
                    var posted = await host.PostCommentAsync(issueKey, says, CancellationToken.None, []);
                    return $"Comment posted on {posted.IssueKey}.";
                });
                footerLeft = preview;
                break;
            }
            case SupportedActions.Comment when issueKey is not null:
            {
                Func<Task> Post = null!; // set below, once the attachments exist
                static bool Ctrl() => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                var text = new TextBox
                {
                    PlaceholderText = "Write a comment. Type @name to tag someone. Ctrl+Enter sends.",
                    AcceptsReturn = true, // before Text: a single-line TextBox keeps only the first line of what it's given
                    TextWrapping = TextWrapping.Wrap,
                    MinHeight = 76,
                    Padding = new Thickness(10, 7, 10, 7),
                };
                // AI writes "@Full Name"; make it a real tag. TextBox lines end in "\r".
                text.Text = Handles.Tag(a.Comment ?? "", host.Settings.Team).Replace("\r\n", "\n").Replace('\n', '\r');
                Calm(text);
                SelectAfterMentions(text);
                var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                void UpdateTags()
                {
                    chips.Children.Clear();
                    var who = CommentService.Mentioned(text.Text, host.Settings.Team);
                    TextBlock Label(string text, string brush)
                    {
                        var t = Text(text, "CaptionTextBlockStyle", brush);
                        t.VerticalAlignment = VerticalAlignment.Center; // level with the middle of the name chips
                        return t;
                    }
                    var invites = CommentService.Invited(text.Text, host.Settings.DiscordChannels);
                    var branches = CommentService.TaggedBranches(text.Text, host.Settings.BaseBranches);
                    if (who.Count == 0 && invites.Count == 0 && branches.Count == 0) { chips.Children.Add(Label("No one tagged", "TextFillColorTertiaryBrush")); return; }
                    if (who.Count > 0)
                    {
                        chips.Children.Add(Label("Notifies", "TextFillColorSecondaryBrush"));
                        foreach (var m in who) chips.Children.Add(Chip(PeopleNames.Of(m)));
                    }
                    if (invites.Count > 0)
                    {
                        chips.Children.Add(Label("Invites to", "TextFillColorSecondaryBrush"));
                        foreach (var c in invites) chips.Children.Add(Chip(c.Name));
                    }
                    if (branches.Count > 0)
                    {
                        chips.Children.Add(Label(branches.Count == 1 ? "Branch" : "Branches", "TextFillColorSecondaryBrush"));
                        foreach (var b in branches) chips.Children.Add(Chip(b));
                    }
                }
                text.TextChanged += (_, _) => UpdateTags();
                UpdateTags();
                // Ctrl+Enter sends, like the Send button (plain Enter is a new line). Added before the @ popup so it wins there too.
                text.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key != Windows.System.VirtualKey.Enter || !Ctrl()) return;
                    e.Handled = true;
                    if (button.IsEnabled && text.Text.Trim().Length > 0) _ = Post();
                };
                MentionPopup.Attach(text, () => host.Settings.Team, () => host.Settings.DiscordChannels, () => host.Settings.BaseBranches);
                // Attached files (any type; images show inside the comment): the shared list under the box.
                var attached = new AttachedFiles(ShowError);
                addImages = files => attached.Add(files);

                // Every paste is read here (the decision needs the clipboard's text, which is async): screenshots,
                // image files and image paths attach; anything else is inserted as text at the caret (a long text
                // can be turned into an attached file).
                text.Paste += async (_, e) =>
                {
                    e.Handled = true;
                    try
                    {
                        var (pasted, plain) = await Images.ReadPasteAsync(Clipboard.GetContent(), anyFile: true);
                        if (pasted.Count > 0) { addImages(pasted); return; }
                        if (string.IsNullOrEmpty(plain)) return;
                        PasteText(text, plain, files => addImages(files)); // a long paste can become a file
                    }
                    catch (Exception ex) { ShowError("Couldn't paste: " + ex.Message); }
                };

                attachButton = IconButton("", "Attach files");
                attachButton.Click += async (_, _) => await attached.PickAsync();

                // Editing a posted comment (CommentEdit): a line over the box says so, Send becomes Save, Cancel
                // (or Esc) puts back what was being typed before. New files can't be added to a posted comment here.
                var editLine = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Visibility = Visibility.Collapsed,
                    Children =
                    {
                        new FontIcon { Glyph = "", FontSize = 12, Foreground = Theme.B(Theme.Current.AccentText), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = "Editing your comment above", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.AccentText), VerticalAlignment = VerticalAlignment.Center },
                    },
                };
                string? editing = null, before = null;
                IReadOnlyCollection<string> editFiles = [];
                void EndEdit()
                {
                    if (editing is null) return;
                    editing = null;
                    text.Text = before ?? "";
                    before = null;
                    editLine.Visibility = Visibility.Collapsed;
                    cancelEdit!.Visibility = Visibility.Collapsed;
                    attachButton!.Visibility = attached.Root.Visibility = Visibility.Visible;
                    Relabel(button, glyph, verb);
                    edit?.Ended();
                }
                if (edit is not null)
                {
                    cancelEdit = CrewButton("", "Cancel");
                    cancelEdit.Visibility = Visibility.Collapsed;
                    cancelEdit.Click += (_, _) => EndEdit();
                    text.PreviewKeyDown += (_, e) =>
                    {
                        if (e.Key != Windows.System.VirtualKey.Escape || editing is null) return;
                        e.Handled = true;
                        EndEdit();
                    };
                    edit.Bind((id, markup, files) =>
                    {
                        if (editing is null) before = text.Text; // what was being typed comes back after
                        editing = id;
                        editFiles = files;
                        text.Text = Handles.Tag(markup, host.Settings.Team).Replace("\r\n", "\n").Replace('\n', '\r');
                        editLine.Visibility = Visibility.Visible;
                        cancelEdit.Visibility = Visibility.Visible;
                        attachButton!.Visibility = attached.Root.Visibility = Visibility.Collapsed;
                        Relabel(button, "", "Save");
                        ShowError("");
                        text.Focus(FocusState.Programmatic);
                        text.Select(text.Text.Length, 0);
                    }, EndEdit);
                }

                // The box empties the moment the comment is sent (not when the issue reloads, ~2 s later);
                // if Jira refuses it, the text and files come back so nothing is lost.
                Post = () => editing is { } commentId ? Run(async () =>
                {
                    // An edit: saved in place; the box goes back to what was being typed before.
                    await host.EditCommentAsync(issueKey, commentId, text.Text, editFiles, CancellationToken.None);
                    EndEdit();
                    return $"Comment edited on {issueKey.ToUpperInvariant()}.";
                }) : Run(async () =>
                {
                    var sent = text.Text;
                    var files = attached.Take();
                    text.Text = "";
                    try
                    {
                        var posted = await host.PostCommentAsync(issueKey, sent, CancellationToken.None, files);
                        var n = files.Count;
                        return n == 0 ? $"Comment posted on {posted.IssueKey}." : $"Comment with {n} file{(n == 1 ? "" : "s")} posted on {posted.IssueKey}.";
                    }
                    catch
                    {
                        if (text.Text.Length == 0) text.Text = sent;
                        attached.Add(files, at: 0);
                        throw;
                    }
                });
                button.Click += async (_, _) => await Post();
                body.Children.Add(editLine);
                body.Children.Add(text);
                body.Children.Add(attached.Root);
                body.Children.Add(LinksUnder(text));
                // AI: write a comment from the issue's context, or improve what's typed, and put it in the box.
                aiButton = IconButton("\uE945", "Write with AI");
                aiButton.Click += async (_, _) =>
                {
                    aiButton.IsEnabled = false;
                    text.IsEnabled = false;
                    var icon = aiButton.Content;
                    aiButton.Content = Bone(16, 16, 8); // skeleton while the AI writes
                    ShowError("");
                    try
                    {
                        var r = await host.WriteCommentAsync(issueKey, text.Text, CancellationToken.None);
                        if (r.Text is { } written)
                        {
                            var tagged = Handles.Tag(written, host.Settings.Team);
                            text.Text = tagged;
                            text.SelectionStart = tagged.Length;
                        }
                        else ShowError("AI couldn't write a comment: " + r.Error);
                    }
                    catch (Exception ex) { ShowError("AI couldn't write a comment: " + ex.Message); }
                    finally
                    {
                        aiButton.Content = icon;
                        aiButton.IsEnabled = true;
                        text.IsEnabled = true;
                    }
                };
                footerLeft = chips;
                break;
            }
            case SupportedActions.Transition when issueKey is not null && a.Transition is { } target:
                button.Click += async (_, _) => await Run(async () =>
                {
                    var t = await host.TransitionAsync(issueKey, target, CancellationToken.None);
                    return $"{issueKey} moved to {t.ToStatus}.";
                });
                footerLeft = Text($"Moves {issueKey} to {target}", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
                break;
            case SupportedActions.Assign when issueKey is not null && a.Assignee is { } member:
                button.Click += async (_, _) => await Run(async () =>
                {
                    await host.AssignAsync(issueKey, member, CancellationToken.None);
                    return $"{issueKey} assigned to {PeopleNames.Of(member)}.";
                });
                footerLeft = Chip(PeopleNames.Of(member));
                break;
            case SupportedActions.Unassign when issueKey is not null:
                button.Click += async (_, _) => await Run(async () =>
                {
                    await host.UnassignAsync(issueKey, CancellationToken.None);
                    return $"{issueKey} unassigned.";
                });
                footerLeft = Text("Puts it back in the pool", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
                break;
            case SupportedActions.AssignWork when person is not null:
            {
                // Search the unassigned To Do issues by key, summary words or priority; every word must match.
                var pick = new AutoSuggestBox
                {
                    PlaceholderText = "Loading unassigned To Do issues…",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    IsEnabled = false,
                    QueryIcon = new SymbolIcon(Symbol.Find),
                    UpdateTextOnSelect = false, // suggestions are rows (label + open button): the text is set from the label
                };
                var options = new List<(string Key, string Label)>();
                string? chosen = null;
                var openingIssue = false;
                // A suggestion: the issue's label, with a button at the end that opens it in a Crew tab.
                UIElement Row((string Key, string Label) o)
                {
                    var open = IconButton("\uE8A7", $"Open {o.Key} in a tab");
                    open.Width = open.Height = 30;
                    // The list takes the click for picking the row (and closes, removing this button) before the
                    // button's Click fires: act on the press instead, and skip the row pick that follows.
                    open.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
                    {
                        e.Handled = true;
                        openingIssue = true;
                        pick.IsSuggestionListOpen = false;
                        App.OpenIssue(o.Key);
                    }), handledEventsToo: true);
                    var label = new TextBlock { Text = o.Label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                    var row = new Grid { Tag = o.Key, ColumnSpacing = 8, Children = { label, open } };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    Grid.SetColumn(open, 1);
                    return row;
                }
                string? KeyOf(object? item) => (item as FrameworkElement)?.Tag as string;
                void Show(string query)
                {
                    var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var hits = options.Where(o => words.All(w => o.Label.Contains(w, StringComparison.OrdinalIgnoreCase))).Take(60).Select(Row).ToList<object>();
                    pick.ItemsSource = hits.Count > 0 ? hits : new List<object> { "No issues match" };
                    pick.IsSuggestionListOpen = true;
                    openingIssue = false;
                }
                // Read when it shows, and again when it's clicked: an issue made, taken or deleted meanwhile shows or goes.
                async Task LoadAsync()
                {
                    try
                    {
                        await host.OpenIssues.CheckAsync(); // a change drops the kept unassigned issues
                        var list = await host.UnassignedAsync(CancellationToken.None);
                        var now = list.Select(i => (i.Key, $"{i.Key}  {i.Summary}{(i.Priority is { } p ? "  ·  " + p : "")}")).ToList();
                        if (options.Count > 0 && now.SequenceEqual(options)) return;
                        options.Clear();
                        options.AddRange(now);
                        if (chosen is not null && options.All(o => o.Key != chosen)) { chosen = null; pick.Text = ""; }
                        if (pick.IsSuggestionListOpen && chosen is null) Show(pick.Text);
                        pick.PlaceholderText = list.Count == 0 ? "No unassigned To Do issues" : $"Search {list.Count} unassigned issues: key, words, priority…";
                        pick.IsEnabled = list.Count > 0;
                    }
                    catch (Exception ex) { if (options.Count == 0) pick.PlaceholderText = "Couldn't load issues"; ShowError(ex.Message); }
                }
                pick.Loaded += (_, _) => { if (options.Count == 0) _ = LoadAsync(); };
                pick.GotFocus += (_, _) => { if (pick.Text.Length == 0 && options.Count > 0) Show(""); _ = LoadAsync(); };
                pick.TextChanged += (box, e) =>
                {
                    if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
                    chosen = null;
                    Show(box.Text);
                };
                pick.SuggestionChosen += (_, e) =>
                {
                    if (openingIssue) { openingIssue = false; return; } // the row's open button, not a pick
                    if (KeyOf(e.SelectedItem) is not { } key) return;
                    if (options.FirstOrDefault(o => o.Key == key).Label is not { } picked) return; // gone meanwhile
                    chosen = key;
                    pick.Text = picked;
                };
                pick.QuerySubmitted += (_, e) =>
                {
                    var label = KeyOf(e.ChosenSuggestion) is { } key ? options.FirstOrDefault(o => o.Key == key).Label : null;
                    if (label is null)
                    {
                        var words = pick.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        var hits = options.Where(o => words.All(w => o.Label.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
                        if (hits.Count == 1) label = hits[0].Label;
                    }
                    if (options.FirstOrDefault(o => o.Label == label) is { Key: not null } hit)
                    {
                        chosen = hit.Key;
                        pick.Text = hit.Label;
                        pick.IsSuggestionListOpen = false;
                    }
                };
                var plan = new PlanPicker();
                button.Click += async (_, _) =>
                {
                    if (chosen is not string key) { ShowError("Search and pick an issue first."); return; }
                    if (plan.Problem is { } problem) { ShowError(problem); return; }
                    var p = plan.Plan;
                    await Run(async () =>
                    {
                        await host.AssignAsync(key, person, CancellationToken.None, p);
                        return $"{key} assigned to {PeopleNames.Of(person)} · {p.Points} pts · due {p.Due:ddd d MMM}.";
                    });
                };
                body.Children.Add(pick);
                body.Children.Add(plan.Root);
                footerLeft = Chip(PeopleNames.Of(person));
                break;
            }
            case SupportedActions.NewTask when person is not null:
            {
                button.Click += (_, _) =>
                {
                    newTaskFor?.Invoke("@task \"", person);
                    onDone($"Describe the task for {PeopleNames.Of(person)} in the New issue box.");
                };
                footerLeft = Text($"Starts a task for {PeopleNames.Of(person)} in the New issue box", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush");
                break;
            }
            default:
                return new StackPanel(); // not runnable here
        }

        var footer = new Grid { ColumnSpacing = 10, HorizontalAlignment = HorizontalAlignment.Stretch };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (footerLeft is FrameworkElement fl) { fl.VerticalAlignment = VerticalAlignment.Center; fl.HorizontalAlignment = HorizontalAlignment.Left; footer.Children.Add(fl); }
        Grid.SetColumn(busy, 1);
        Grid.SetColumn(button, 2);
        footer.Children.Add(busy);
        footer.Children.Add(button);
        if (aiButton is not null || attachButton is not null)
        {
            // Same slot as busy (an empty placeholder), so the tools sit right before Send: attach, then AI.
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            if (attachButton is not null) tools.Children.Add(attachButton);
            if (aiButton is not null) tools.Children.Add(aiButton);
            if (cancelEdit is not null)
            {
                cancelEdit.Margin = new Thickness(6, 0, 0, 0);
                tools.Children.Add(cancelEdit);
            }
            Grid.SetColumn(tools, 1);
            footer.Children.Add(tools);
        }
        body.Children.Add(footer);
        body.Children.Add(status);

        var card = bare ? new Border { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), Child = body } : CardShell(body); // bare: a clear background, so files can still be dropped on it
        if (addImages is { } add) AcceptImageDrops(card, add, ShowError, anyFile: true);
        return card;
    }

    private static Border CardShell(UIElement body) => new()
    {
        Background = Brush("CrewPageBackground"),
        BorderBrush = Brush("CrewDivider"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(14, 12, 14, 12),
        Child = body,
    };

    /// <summary>The green "✓ Replied" / "✓ Moved to Done · 2h ago" status of an action already taken.</summary>
    public static Border TakenPill(Crew.Core.State.ActionTaken t)
    {
        var ago = Crew.Core.Board.BoardView.Ago(t.At, DateTimeOffset.UtcNow);
        var text = t.Kind switch
        {
            "comment" => "✓ Replied · ",
            "assigned" when t.Target.StartsWith("PERSON:") => $"✓ Assigned {t.Note} · ",
            "assigned" => $"✓ Assigned to {t.Note} · ",
            "moved" => $"✓ Moved to {t.Note} · ",
            "unassigned" => "✓ Unassigned · ",
            _ => "✓ Done · ",
        } + ago;
        var hex = Theme.Current.Success;
        return new Border
        {
            Background = Theme.Soft(hex),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 1, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, CharacterSpacing = 40, Foreground = Theme.B(Theme.TextOn(hex)) },
        };
    }

    /// <summary>
    /// The action taken on the issue (since <paramref name="since"/>) that carries out this suggestion, if any:
    /// a comment for a comment, a move to the same status, an assign to the same person, an unassign.
    /// </summary>
    public static Crew.Core.State.ActionTaken? TakenFor(ActionSpec a, IReadOnlyList<Crew.Core.State.ActionTaken> taken, IReadOnlyList<Transition>? transitions = null) =>
        taken.FirstOrDefault(t => a.Type switch
        {
            SupportedActions.Comment => t.Kind == "comment",
            SupportedActions.Transition => t.Kind == "moved" && a.Transition is { } name
                && (t.Note.Equals(name, StringComparison.OrdinalIgnoreCase)
                    || transitions?.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.ToStatus.Equals(t.Note, StringComparison.OrdinalIgnoreCase) == true),
            SupportedActions.Assign => t.Kind == "assigned" && a.Assignee is { } m && t.Note == m.DisplayName,
            SupportedActions.Unassign => t.Kind == "unassigned",
            _ => false,
        });

    /// <summary>A suggestion already carried out: its title with the green status, the reason, and what was posted. No controls.</summary>
    public static UIElement BuildTaken(ActionSpec a, Crew.Core.State.ActionTaken t)
    {
        var (glyph, _, _) = Look(a.Type);
        var header = new Grid { ColumnSpacing = 10 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Brush("TextFillColorTertiaryBrush"), VerticalAlignment = VerticalAlignment.Center };
        var title = Highlighted(a.Label, "BodyStrongTextBlockStyle", "TextFillColorSecondaryBrush");
        title.VerticalAlignment = VerticalAlignment.Center;
        var pill = TakenPill(t);
        Grid.SetColumn(title, 1);
        Grid.SetColumn(pill, 2);
        header.Children.Add(icon);
        header.Children.Add(title);
        header.Children.Add(pill);
        var body = new StackPanel { Spacing = 8, Children = { header } };
        if (t.Kind == "comment" && t.Note.Length > 0)
        {
            var quote = Text($"“{t.Note}”", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush");
            quote.FontStyle = Windows.UI.Text.FontStyle.Italic;
            quote.MaxLines = 3;
            quote.TextTrimming = TextTrimming.CharacterEllipsis;
            quote.Margin = new Thickness(24, 0, 0, 0);
            body.Children.Add(quote);
        }
        return CardShell(body);
    }

    /// <summary>
    /// Image files dragged onto the card are attached. Registered with handledEventsToo: the comment box
    /// handles drags itself (for text) and would otherwise swallow file drops.
    /// </summary>
    internal static void AcceptImageDrops(UIElement card, Action<IReadOnlyList<UploadFile>> add, Action<string> showError, bool anyFile = false)
    {
        card.AllowDrop = true;
        card.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Attach";
            e.Handled = true;
        }), handledEventsToo: true);
        card.AddHandler(UIElement.DropEvent, new DragEventHandler(async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.Handled = true;
            var deferral = e.GetDeferral();
            try
            {
                var files = await Images.FromItemsAsync(await e.DataView.GetStorageItemsAsync(), anyFile);
                if (files.Count == 0) showError("Only images can be attached (png, jpg, gif, bmp, webp).");
                else add(files);
            }
            catch (Exception ex) { showError("Couldn't attach: " + ex.Message); }
            finally { deferral.Complete(); }
        }), handledEventsToo: true);
    }

    /// <summary>Icon, type tag and the one-word button for each supported action.</summary>
    private static (string Glyph, string Tag, string Verb) Look(string type) => type switch
    {
        SupportedActions.Comment => ("", "Comment", "Send"),
        SupportedActions.Transition => ("", "Status", "Move"),
        SupportedActions.Assign => ("", "Assign", "Assign"),
        SupportedActions.Unassign => ("", "Unassign", "Unassign"),
        SupportedActions.AssignWork => ("", "Give work", "Assign"),
        SupportedActions.NewTask => ("", "New task", "Start"),
        _ => ("", "Action", "Run"),
    };

    /// <summary>
    /// First click into a pre-filled comment selects everything after the leading @mentions, so typing replaces
    /// the AI's wording but keeps the tags. Opening the card (which focuses the box) selects nothing, and
    /// later clicks place the caret as usual.
    /// </summary>
    private static void SelectAfterMentions(TextBox t)
    {
        var done = false;
        // Released, not pressed: the click places the caret on press, which would undo the selection.
        t.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) =>
        {
            if (done || string.IsNullOrEmpty(t.Text) || t.SelectionLength > 0) return; // a drag-select wins
            done = true;
            t.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                var start = System.Text.RegularExpressions.Regex.Match(t.Text, @"^(\s*@\S+)*\s*").Length;
                if (start >= t.Text.Length) return;
                t.Select(start, t.Text.Length - start);
            });
        }), handledEventsToo: true);
    }

    /// <summary>A quieter text box background so a pre-filled comment doesn't glare.</summary>
    internal static void Calm(TextBox t)
    {
        var bg = Brush("CardBackgroundFillColorDefaultBrush");
        t.Resources["TextControlBackground"] = bg;
        t.Resources["TextControlBackgroundPointerOver"] = Brush("CardBackgroundFillColorSecondaryBrush");
        t.Resources["TextControlBorderBrush"] = Brush("CrewDivider");
        t.Resources["TextControlBorderBrushPointerOver"] = Brush("CrewDivider");
        t.Background = bg;
        t.BorderBrush = Brush("CrewDivider");
    }

    /// <summary>A small name chip (e.g. who a comment will notify).</summary>
    public static Border Chip(string name)
    {
        var parts = name.Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
        var initials = string.Concat(parts.Take(2).Select(p => char.ToUpperInvariant(p[0])));
        var avatar = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = Theme.Soft(Theme.Current.Accent),
            Child = new TextBlock
            {
                Text = initials,
                FontSize = 8.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.B(Theme.Current.AccentText),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        return new Border
        {
            Background = Brush("CrewChipBackground"),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(5, 4, 12, 4),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { avatar, new TextBlock { Text = name, FontSize = 12, Foreground = Brush("CrewChipForeground"), VerticalAlignment = VerticalAlignment.Center } },
            },
        };
    }

    /// <summary>Flyout presenter wide enough for the action box, with even padding on every side.</summary>
    public static Style WideFlyout() => new(typeof(FlyoutPresenter))
    {
        BasedOn = WindowHelpers.FlyoutBase(),
        Setters =
        {
            new Setter(Control.BackgroundProperty, Brush("CardBackgroundFillColorDefaultBrush")),
            new Setter(Control.BorderBrushProperty, Brush("CrewDivider")),
            new Setter(Control.BorderThicknessProperty, new Thickness(1)),
            new Setter(Control.CornerRadiusProperty, new CornerRadius(10)),
            new Setter(FrameworkElement.MaxWidthProperty, 640.0),
            new Setter(Control.PaddingProperty, new Thickness(20, 18, 20, 18)),
            new Setter(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
        },
    };

    public static TeamMember? Member(string? name) => name is null ? null : InsightService.FindMember(name, AppHost.Instance.Settings.Team);
}
