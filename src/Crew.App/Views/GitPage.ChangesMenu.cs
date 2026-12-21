using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Foundation;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The uncommitted changes' right-click menu, one for every list of them (the Files tab's Changes pane, Commit's list;
/// Files' tree takes the same items for a changed file): <see cref="FileOpenItems"/> (Open, Run, Open with app, Show
/// changes, Ask Claude, as the tree has them), Rollback, Locate, Show in Explorer, the paths, and for a file git doesn't
/// track yet Add to .gitignore and Delete. A folder's row: Rollback (everything under it) and Show in Explorer.
/// Rollback (Ctrl+Alt+Z, as in PyCharm) asks at the row (<see cref="InlineConfirm"/>), then puts the files back as the
/// last commit has them (<see cref="GitRollback"/>, which keeps them first): the toast's Undo, or the Changes pane's ⋯ →
/// Undo rollback, brings them back. Only a click rolls back.
/// </summary>
internal sealed partial class GitPage
{
    private readonly GitRollback _rollback = new(new ProcessGitRunner());

    /// <summary>Where a rollback keeps the files before it changes them (each rollback a folder, kept two weeks).</summary>
    private static string RollbackRoot => Path.Combine(Paths.LocalState, "rollback");

    /// <summary>This session's rollbacks that can still be undone, newest last (by repo in each backup).</summary>
    private readonly List<RollbackBackup> _rolledBack = [];

    /// <summary>
    /// A file's own items, the same in every menu the file has (Files' tree, the Changes pane, Commit's list): Open, Run,
    /// Open with app, Show changes (when it changed), Ask Claude. <paramref name="leaving"/> runs first for each (the
    /// Commit panel closes before the file opens).
    /// </summary>
    private void FileOpenItems(MenuFlyout menu, string path, string status, Action? leaving = null)
    {
        void Add(string text, string glyph, Action run, string? keys = null, bool enabled = true) =>
            menu.Items.Add(MenuItem(text, glyph, () => { leaving?.Invoke(); run(); }, keys, enabled));
        var there = File.Exists(FullOf(path));
        Add("Open", "\uE8E5", () => _ = OpenTabAsync(path, focus: true), "Enter", enabled: there);
        if (there && RunOf(path) is { } run) Add(run.Title.StartsWith("Test ") ? "Run tests" : "Run", "\uE768", () => RunFile(path), "Ctrl+Shift+F10");
        if (there) Add("Open with app", "\uE7AC", () => OpenWithApp(FullOf(path)));
        if (status is "M" or "R") Add("Show changes", "\uE8A0", () => _ = ShowChangesAsync(path));
        Add("Ask Claude", "\uE8BD", () => _ = AskAboutAsync(path));
    }

    /// <summary>Rollback for the picked rows (files and folders): off when none of them has a change.</summary>
    private MenuFlyoutItem RollbackItem(IReadOnlyList<string> picked, FrameworkElement at, Point? where) =>
        Danger(MenuItem("Rollback", "\uE777", () => _ = RollbackAsync(picked, at, where), "Ctrl+Alt+Z",
            enabled: GitRollback.Covered(_changes, picked).Count > 0));

    /// <summary>
    /// The menu for changed files picked in a list of the changes (<paramref name="isFolder"/>: a folder row's path).
    /// <paramref name="leaving"/>: runs before an item that shows something elsewhere (Commit's panel closes).
    /// </summary>
    private void ShowChangeMenu(FrameworkElement at, Point where, IReadOnlyList<string> picked, Func<string, bool> isFolder, Action? leaving = null)
    {
        if (picked.Count == 0 || _repo.Length == 0) return;
        var menu = new MenuFlyout();
        void Add(MenuFlyoutItem item) => menu.Items.Add(item);
        void Line() { if (menu.Items.Count > 0 && menu.Items[^1] is not MenuFlyoutSeparator) menu.Items.Add(new MenuFlyoutSeparator()); }
        void Leave(Action run) { leaving?.Invoke(); run(); }
        var many = picked.Count > 1;
        var single = many ? null : picked[0];
        var folder = single is not null && isFolder(single);
        if (single is not null && !folder && _changes.FirstOrDefault(c => c.Path == single) is { } change)
        {
            FileOpenItems(menu, single, change.Status, leaving);
            Line();
        }
        Add(RollbackItem(picked, at, where));
        Line();
        if (single is not null)
        {
            if (!folder) Add(MenuItem("Locate", "\uE81D", () => Leave(() => LocateInFiles(single)), enabled: File.Exists(FullOf(single))));
            Add(MenuItem("Show in Explorer", "\uE838", () => RevealNearest(single, folder)));
            Line();
        }
        if (!folder)
        {
            var paths = picked.Where(p => !isFolder(p)).ToList();
            Add(MenuItem(many ? "Copy paths" : "Copy path", "\uE71B", () => CopyText(string.Join(Environment.NewLine, paths.Select(FullOf))), "Ctrl+Shift+C"));
            Add(MenuItem(many ? "Copy relative paths" : "Copy relative path", "\uE71B", () => CopyText(string.Join(Environment.NewLine, paths))));
            // Files git doesn't track yet: kept out of git, or deleted (to the Recycle Bin, asked at the row).
            if (paths.Count == picked.Count && paths.All(p => _changes.Any(c => c.Path == p && c.Untracked)))
            {
                Line();
                // Files' own actions; the changes are read again after (the folder isn't watched while Files is hidden).
                Add(MenuItem("Add to .gitignore", "\uE8F8", async () => { await IgnoreAsync(paths); await ReadChangesAsync(); }));
                Add(Danger(MenuItem(many ? $"Delete {paths.Count} files" : "Delete", "\uE74D", async () => { await DeleteAsync(paths, at, where); await ReadChangesAsync(); }, "Delete")));
            }
        }
        while (menu.Items.Count > 0 && menu.Items[^1] is MenuFlyoutSeparator) menu.Items.RemoveAt(menu.Items.Count - 1);
        menu.ShowAt(at, new FlyoutShowOptions { Position = where });
    }

    /// <summary>Locate from outside Files (Commit's list): Files shows, with the file picked in its tree.</summary>
    private void LocateInFiles(string path)
    {
        if (_tabs.Selected != FilesTab)
        {
            _tabs.Select(FilesTab);
            ShowLeft();
            PlaceChanged();
        }
        Locate(path, focus: true);
    }

    /// <summary>Explorer at a file (picked), or at the nearest folder that's still there (a deleted file's).</summary>
    private void RevealNearest(string path, bool folder)
    {
        var full = FullOf(path);
        if (folder ? Directory.Exists(full) : File.Exists(full)) { Reveal(full, select: !folder); return; }
        var up = RepoFileOps.Parent(path);
        while (up.Length > 0 && !Directory.Exists(FullOf(up))) up = RepoFileOps.Parent(up);
        Reveal(FullOf(up), select: false);
    }

    // ---- Rollback ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// Rolls back the changes under the picked rows, asked first at <paramref name="at"/> (null: at the last picked
    /// row, for Ctrl+Alt+Z). A file in conflict (a merge under way) is left as it is; when that's all there is, a toast
    /// says to finish the merge.
    /// </summary>
    private async Task RollbackAsync(IReadOnlyList<string> picked, FrameworkElement? at, Point? where = null)
    {
        var repo = _repo;
        if (repo.Length == 0 || picked.Count == 0) return;
        if (_busy) { Toast(_root, "Wait for the git action under way to finish.", error: true); return; }
        var covered = GitRollback.Covered(_changes, picked);
        var conflicted = covered.Where(c => c.Status == "C").ToList();
        var going = covered.Where(c => c.Status != "C").ToList();
        if (going.Count == 0)
        {
            if (conflicted.Count > 0) ConflictToast(conflicted);
            else Toast(_root, "No changes to roll back here.");
            return;
        }
        var question = going.Count == 1 ? $"Rollback {RepoFileOps.NameOf(going[0].Path)}?" : $"Rollback {going.Count} files?";
        var note = "Back to the last commit." + (going.Any(c => c.Status == "A") ? " New files go to the Recycle Bin." : "")
            + (conflicted.Count == 0 ? "" : conflicted.Count == 1 ? $" {RepoFileOps.NameOf(conflicted[0].Path)} is in conflict: it stays." : $" {conflicted.Count} in conflict stay.");
        var items = going.Count == 1 ? null : going.Select(c => c.From is { } from ? $"{from} → {c.Path}" : c.Path).ToList();
        var anchor = at is { XamlRoot: not null } ? at : RowFor(picked[^1]);
        if (!await InlineConfirm.AtAsync(anchor, question, "Rollback", note, items, where: at is null ? null : where, glyph: "\uE777")) return;
        if (repo == _repo) await RollbackConfirmedAsync(picked);
    }

    /// <summary>What a rollback left, in a few words: "sub: a submodule, left as it is".</summary>
    private static string Left(IReadOnlyList<(string Path, string Why)> left) =>
        left.Count == 1 ? $"{RepoFileOps.NameOf(left[0].Path)} is {left[0].Why}: left as it is" : $"{left.Count} left as they are ({string.Join(", ", left.Select(l => l.Why).Distinct())})";

    /// <summary>Rollback leaves a file in conflict alone: the toast says to finish the merge, and Ask Claude helps.</summary>
    private void ConflictToast(IReadOnlyList<WorkChange> conflicted)
    {
        var what = conflicted.Count == 1 ? RepoFileOps.NameOf(conflicted[0].Path) + " is" : $"{conflicted.Count} files are";
        Toast(_root, $"{what} in conflict: finish the merge first (resolve, or abort it).", error: true,
            ("Ask Claude", () => Ask($"{string.Join(", ", conflicted.Select(c => c.Path))} {(conflicted.Count == 1 ? "is" : "are")} in conflict from a merge under way. Help me resolve it, or abort the merge.")));
    }

    /// <summary>Rollback all (the Changes pane's ⋯): asked in the pane's header itself, which the question takes for a moment.</summary>
    private async Task RollbackAllAsync()
    {
        var going = _changes.Count(c => c.Status != "C");
        if (going == 0) { if (_changes.Count > 0) ConflictToast(_changes); return; }
        if (!await InlineConfirm.InPlaceAsync(_workHead, going == 1 ? $"Rollback {RepoFileOps.NameOf(_changes.First(c => c.Status != "C").Path)}?" : $"Rollback {going} files?", "Rollback", "\uE777")) return;
        await RollbackConfirmedAsync([""]);
    }

    /// <summary>
    /// A rollback asked for and answered yes: unsaved edits in the files' tabs are saved first (as PyCharm does), so the
    /// backup has them and Undo brings them back; then it runs, and the toast says what it did, with Undo.
    /// </summary>
    private async Task RollbackConfirmedAsync(IReadOnlyList<string> picked)
    {
        var repo = _repo;
        var covered = GitRollback.Covered(_changes, picked);
        foreach (var tab in OpenTabs(t => !t.Diff && t.Dirty && covered.Any(c => c.Path == t.Path && c.Status != "C")).ToList())
            if (!await SaveTabAsync(tab))
            {
                Toast(_root, $"{RepoFileOps.NameOf(tab.Path)} isn't saved: nothing was rolled back.", error: true);
                return;
            }
        if (_busy || repo != _repo) return;
        RollbackResult result;
        _busy = true;
        try { result = await Task.Run(() => _rollback.RollbackAsync(repo, picked, RollbackRoot, RecycleBin.Send, CancellationToken.None)); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git rollback", ex);
            Toast(_root, "Couldn't roll back: " + First(ex.Message), error: true);
            await ReadChangesAsync();
            return;
        }
        finally { _busy = false; }
        var n = result.RolledBack.Count;
        Log.Write($"git rollback {n} file{(n == 1 ? "" : "s")}" + (result.Left.Count > 0 ? $", {result.Left.Count} left" : ""));
        if (result.Backup is { } backup) _rolledBack.Add(backup);
        await AfterRollbackAsync(result.RolledBack.SelectMany(c => c.From is { } from ? new[] { c.Path, from } : [c.Path]).ToList(), result.Removed);
        _ = Task.Run(() => GitRollback.Prune(RollbackRoot, TimeSpan.FromDays(14), DateTimeOffset.UtcNow));
        if (n == 0)
        {
            var conflicted = covered.Where(c => result.Left.Any(l => l.Path == c.Path && l.Why == "in conflict")).ToList();
            if (conflicted.Count > 0 && conflicted.Count == result.Left.Count) ConflictToast(conflicted);
            else Toast(_root, result.Left.Count > 0 ? "Nothing rolled back: " + Left(result.Left) : "No changes to roll back here.", error: true);
            return;
        }
        var text = (n == 1 ? $"Rolled back {RepoFileOps.NameOf(result.RolledBack[0].Path)}" : $"Rolled back {n} files")
            + (result.Left.Count > 0 ? " · " + Left(result.Left) : "");
        Toast(_root, text, action: result.Backup is { } b ? ("Undo", () => _ = UndoRollbackAsync(b)) : null);
    }

    /// <summary>
    /// After a rollback or its undo: the changes are read again (their rows go or come back in place, the counts
    /// change), Files' tree and the open file follow the folder, a "changes" diff tab of these files closes, and the tab
    /// of a file taken out of the folder closes (its edits were saved first: the backup has them).
    /// </summary>
    private async Task AfterRollbackAsync(IReadOnlyList<string> paths, IReadOnlyList<string> removed)
    {
        var set = paths.ToHashSet(StringComparer.Ordinal);
        foreach (var tab in OpenTabs(t => (t.Diff && t.DiffKey == "changes:" + t.Path && set.Contains(t.Path)) || (!t.Diff && !t.Dirty && removed.Contains(t.Path))).ToList())
            await CloseTabAsync(tab, ask: false);
        await ReadChangesAsync();
        if (FilesShown) await LoadDirAsync(); // the tree's letters, and the file on screen read again
    }

    /// <summary>Undo: the files as they were before the rollback (their bytes, and what was staged), from its backup.</summary>
    private async Task UndoRollbackAsync(RollbackBackup backup)
    {
        if (!_rolledBack.Contains(backup)) return; // undone already
        if (_busy) { Toast(_root, "Wait for the git action under way to finish.", error: true); return; }
        _busy = true;
        try { await Task.Run(() => _rollback.UndoAsync(backup, RecycleBin.Send, CancellationToken.None)); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error("git rollback undo", ex);
            Toast(_root, "Couldn't undo the rollback: " + First(ex.Message), error: true);
            return;
        }
        finally { _busy = false; }
        _rolledBack.Remove(backup);
        var n = backup.Files.Count;
        Log.Write($"git rollback undone: {n} file{(n == 1 ? "" : "s")}");
        if (backup.Repo == _repo) await AfterRollbackAsync(backup.Entries.Select(e => e.Path).ToList(), []);
        Toast(_root, n == 1 ? $"{RepoFileOps.NameOf(backup.Files[0])} is back as it was" : $"{n} files are back as they were");
    }

    /// <summary>The newest rollback of the repo on screen that can still be undone.</summary>
    private RollbackBackup? LastRollback() => _rolledBack.LastOrDefault(b => b.Repo == _repo);

    /// <summary>A picked row of Files' tree (a key's question opens there), else of the Changes pane, else the tree.</summary>
    private FrameworkElement RowFor(string path) =>
        _rowEls.TryGetValue(path, out var f) && f.XamlRoot is not null ? f
        : _workRowEls.TryGetValue(path, out var w) && w.XamlRoot is not null ? w
        : _dirScroll;
}
