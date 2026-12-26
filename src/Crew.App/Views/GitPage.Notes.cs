using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Spec 8: repo notes (what the developer taught Claude in this repo, sent with every thread: the header's Notes,
/// and Remember under an answer) and Share (the thread's summary posted on its issue, or copied as Markdown).
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>Under an answer: Do it (when it shows) and Remember.</summary>
    private FrameworkElement? UnderAnswer(string repo, string id, ChatTurn turn)
    {
        var doIt = DoItButton(repo, id, turn);
        if (turn.Role != ChatTurn.Claude || turn.Error is not null || turn.Text.Length == 0 || turn.By == "Crew") return doIt;
        var remember = CrewButton("\uE70B", "Remember", text: true);
        Hint(remember, "Keep as note");
        remember.Click += async (_, _) => await RememberAsync(repo, Thread(repo, id)?.Link, remember, turn.Text);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Left };
        if (doIt is not null) row.Children.Add(doIt);
        row.Children.Add(remember);
        return row;
    }

    /// <summary>Remember: the answer's first sentence, to edit, kept as a note for the repo.</summary>
    private async Task RememberAsync(string repo, string? link, FrameworkElement at, string answer)
    {
        // A linked project's: kept in each of its repositories, so it holds in their own chats too.
        var linked = link is null ? null : Links().FirstOrDefault(l => l.Id == link);
        var (repos, where) = linked is null ? ([repo], Name(repo)) : (linked.Repos.ToList(), linked.Name);
        var box = new TextBox { Text = RepoNotes.Suggest(answer), TextWrapping = TextWrapping.Wrap, MaxLength = RepoNotes.MaxLength, Width = 320, PlaceholderText = "Note" };
        if (!await InlineConfirm.AtAsync(at, $"Remember in {where}?", "Remember", extra: box, glyph: "\uE70B", focusYes: false, danger: false)) return;
        if (repos.Count(r => _host.RepoNotes.Add(r, box.Text)) > 0) Toast(_root, $"Remembered in {where}");
        else Toast(_root, box.Text.Trim().Length == 0 ? "Nothing to remember." : "Already in the notes.");
    }

    /// <summary>The header's Notes: the repo's notes, each with Forget, and a box to add one.</summary>
    private Button NotesButton()
    {
        var button = IconButton("\uE70B", "Repo notes");
        var rows = new StackPanel { Spacing = 2 };
        var none = new TextBlock { Text = "None yet", FontSize = 12.5 };
        var box = new TextBox { PlaceholderText = "New note", TextWrapping = TextWrapping.Wrap, MaxLength = RepoNotes.MaxLength };
        var add = CrewButton("\uE710", "Add");
        var title = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, CharacterSpacing = 60 };
        var addRow = new Grid { ColumnSpacing = 8 };
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(add, 1);
        addRow.Children.Add(box);
        addRow.Children.Add(add);
        var flyout = new Flyout { Content = new StackPanel { Width = 360, Spacing = 10, Children = { title, none, rows, addRow } } };
        string repo = "";
        FrameworkElement Row(string note)
        {
            var p = P;
            var text = new TextBlock { Text = note, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text1), VerticalAlignment = VerticalAlignment.Center };
            var forget = IconButton("\uE711", "Forget");
            var row = new Grid { ColumnSpacing = 6 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(forget, 1);
            row.Children.Add(text);
            row.Children.Add(forget);
            forget.Click += (_, _) =>
            {
                _host.RepoNotes.Remove(repo, note);
                rows.Children.Remove(row); // only this row: the others stay as they are
                none.Visibility = rows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            };
            return row;
        }
        void Add()
        {
            var note = box.Text;
            if (!_host.RepoNotes.Add(repo, note)) { if (note.Trim().Length > 0) Toast(_root, "Already in the notes."); return; }
            rows.Children.Add(Row(_host.RepoNotes.All(repo)[^1]));
            none.Visibility = Visibility.Collapsed;
            box.Text = "";
        }
        add.Click += (_, _) => Add();
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            Add();
        };
        // Read when it opens: the repo on screen then, and its notes (Remember may have added one meanwhile).
        flyout.Opening += (_, _) =>
        {
            var p = P;
            repo = _repo;
            title.Text = "NOTES \u00B7 " + Name(repo).ToUpperInvariant();
            title.Foreground = none.Foreground = Theme.B(p.Text3);
            rows.Children.Clear();
            foreach (var note in _host.RepoNotes.All(repo)) rows.Children.Add(Row(note));
            none.Visibility = rows.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        button.Click += (_, _) => { if (_repo.Length > 0) flyout.ShowAt(button); };
        return button;
    }

    /// <summary>The header's Share: the thread's summary, posted on its issue or copied as Markdown.</summary>
    private Button ShareButton()
    {
        var button = IconButton("\uE72D", "Share");
        button.Click += (_, _) =>
        {
            if (Thread(ChatRepo, _threadId) is not { Turns.Count: > 0 } thread) { Toast(_root, "Nothing to share yet."); return; }
            ShareThread(button, ChatRepo, _threadId, thread.IssueKey);
        };
        return button;
    }
}
