using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.System;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's Files: what can be done to the folder, each on a click (right-click menu, toolbar, keys, drag): new
/// file and folder, rename, duplicate, delete (to the Recycle Bin), cut, copy and paste (Explorer's clipboard too),
/// drag to move (Ctrl copies; files from Explorer come in), undo, add to .gitignore, copy paths, open elsewhere.
/// Ctrl+N anywhere on the tab while Files shows (an open file too) asks for a new file's name in the middle of the page;
/// no name makes one named after the time.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>The changes made, newest last: Ctrl+Z undoes one batch (a paste of three files is one).</summary>
    private readonly Stack<IReadOnlyList<FileChange>> _undo = new();
    /// <summary>What Copy or Cut put on the clipboard (full paths), to know a paste is ours and whether it was a cut.</summary>
    private (List<string> Full, bool Cut)? _clip;
    private (string Path, Point At)? _press;
    private (string Repo, string Path)? _compareWith;
    /// <summary>The files being dragged from the list (full paths), until the drop is done.</summary>
    private string[]? _dragFiles;

    /// <summary>The file being dragged out of a linked project's repository the page isn't on.</summary>
    private string? _dragOther;
    private DispatcherTimerLite? _openOnHover;
    /// <summary>Ctrl+N's box is open: the key again (from the window and the editor's page both) opens no second one.</summary>
    private bool _newByKey;

    private IEnumerable<string> CutRels() =>
        _clip is { Cut: true } c ? c.Full.Select(f => RepoFileOps.Rel(_repo, f)).OfType<string>() : [];

    /// <summary>Rows that have been dragged once: their drag events are hooked then, not on every row built.</summary>
    private readonly HashSet<FrameworkElement> _dragHooked = [];

    /// <summary>
    /// The rows' right-click menu, double-click (keeps a file's tab) and dragging, taken once by the list
    /// (<see cref="FileTreeView{T}"/>): hooked on every row, they were half the cost of building one.
    /// </summary>
    private void WireRows()
    {
        _dirTree.RowRightTapped = (row, path, folder, at) =>
        {
            if (!_sel.Contains(path)) { Pick([path]); _anchor = path; }
            ShowMenu(row, at, path);
        };
        _dirTree.RowDoubleTapped = (path, folder) => { if (!folder) _ = OpenTabAsync(path, focus: true); };
        WireDrag(_dirTree, null);
    }

    /// <summary>
    /// Dragging rows out of a tree: the page's own (the picked files), or that of a linked project's other repository
    /// (<paramref name="repo"/>; the row under the pointer, the page staying where it is).
    /// </summary>
    private void WireDrag(FileTreeView<RepoFile> tree, string? repo)
    {
        tree.RowPointerPressed = (row, path, e) =>
        {
            var p = e.GetCurrentPoint(row);
            _press = p.Properties.IsLeftButtonPressed ? (path, p.Position) : null;
        };
        tree.RowPointerMoved = async (row, path, e) =>
        {
            if (_press is not { } press || press.Path != path) return;
            var p = e.GetCurrentPoint(row);
            if (!p.Properties.IsLeftButtonPressed) { _press = null; return; }
            if (Math.Abs(p.Position.X - press.At.X) + Math.Abs(p.Position.Y - press.At.Y) < 8) return;
            _press = null;
            tree.Root.ReleasePointerCaptures();
            row.ReleasePointerCaptures();
            if (repo is null && !_sel.Contains(path)) { Pick([path]); _anchor = path; }
            if (row is UIElement u && _dragHooked.Add(row))
            {
                u.DragStarting += DragStarting;
                u.DropCompleted += (_, _) => _dragFiles = null;
            }
            _dragOther = repo is null ? null : RepoFileOps.Full(repo, path);
            try { await row.StartDragAsync(p); }
            catch (Exception ex) { Log.Write("git files: drag: " + ex.Message); }
        };
    }

    // ---- The right-click menu -------------------------------------------------------------------------------------------

    /// <summary>The menu for the picked rows (or, with no path, for the folder's empty space: the top).</summary>
    private void ShowMenu(FrameworkElement at, Point where, string? path)
    {
        var menu = new MenuFlyout();
        var picked = path is null ? [] : _sel.ToList();
        var many = picked.Count > 1;
        var folder = path is not null && IsFolder(path);
        var into = path is null ? "" : folder ? path : RepoFileOps.Parent(path);
        void Add(string text, string glyph, Action run, string? keys = null, bool enabled = true) => menu.Items.Add(MenuItem(text, glyph, run, keys, enabled));
        void Line() { if (menu.Items.Count > 0 && menu.Items[^1] is not MenuFlyoutSeparator) menu.Items.Add(new MenuFlyoutSeparator()); }

        if (path is null || folder)
        {
            Add("New file", "\uE710", () => NewItem(into, folder: false, at), "Ctrl+N");
            Add("New folder", "\uE8F4", () => NewItem(into, folder: true, at));
            Line();
        }
        if (path is not null && !folder && !many)
        {
            FileOpenItems(menu, path, FileAt(path)?.Status ?? ""); // Open, Run, Show changes …: the same in the changes' menus
            Line();
        }
        if (!many)
        {
            var target = path is null ? _repo : FullOf(folder ? path : RepoFileOps.Parent(path));
            Add("Show in Explorer", "\uE838", () => Reveal(path is null ? _repo : FullOf(path), select: path is not null));
            Add("Open in terminal", "\uE756", () => OpenTerminalAt(target));
            if (AgentApps.CodeExe() is not null) Add("Open in VS Code", "\uE943", () => OpenInCode(path is null ? _repo : FullOf(path)));
            if (path is null || folder) Add("Search in folder", "\uE721", () => OpenFind(scope: path, here: true));
            Line();
        }
        if (picked.Count > 0)
        {
            Add("Cut", "\uE8C6", () => _ = ClipAsync(cut: true), "Ctrl+X");
            Add("Copy", "\uE8C8", () => _ = ClipAsync(cut: false), "Ctrl+C");
        }
        Add("Paste", "\uE77F", () => _ = PasteAsync(into), "Ctrl+V", enabled: _clip is not null || ClipHasFiles());
        if (path is not null && !many) Add("Duplicate", "\uE8C8", () => _ = DuplicateAsync(path), "Ctrl+D");
        Line();
        if (picked.Count > 0)
        {
            var paths = picked.Select(FullOf).ToList();
            Add(many ? "Copy paths" : "Copy path", "\uE71B", () => CopyText(string.Join(Environment.NewLine, paths)), "Ctrl+Shift+C");
            Add(many ? "Copy relative paths" : "Copy relative path", "\uE71B", () => CopyText(string.Join(Environment.NewLine, picked)));
            if (!many) Add("Copy name", "\uE8C8", () => CopyText(RepoFileOps.NameOf(path!)));
            Line();
        }
        // Compare: two files picked, or one picked for later, then another.
        var files = picked.Where(p => !IsFolder(p)).ToList();
        if (files.Count == 2 && picked.Count == 2) Add("Compare these", "\uE8A0", () => _ = CompareAsync(files[0], files[1]));
        else if (files.Count == 1 && picked.Count == 1)
        {
            var f = files[0];
            if (_compareWith is { } other && other != (_repo, f)) Add($"Compare with {(other.Repo == _repo ? "" : Name(other.Repo) + "/")}{RepoFileOps.NameOf(other.Path)}", "\uE8A0", () => _ = CompareAsync(other.Path, f, other.Repo));
            Add("Pick to compare", "\uE8A0", () => { _compareWith = (_repo, f); Toast(_root, $"Picked {RepoFileOps.NameOf(f)}: right-click another file to compare."); });
        }
        Line();
        if (picked.Count > 0)
        {
            if (GitRollback.Covered(_changes, picked).Count > 0) menu.Items.Add(RollbackItem(picked, at, where)); // as in the changes' menus
            if (!many) Add("Rename", "\uE8AC", () => Rename(path!), "F2");
            menu.Items.Add(Danger(MenuItem(many ? $"Delete {picked.Count} items" : "Delete", "\uE74D", () => _ = DeleteAsync(picked, at, where), "Delete")));
            var untracked = picked.Where(p => IsFolder(p) || FileAt(p) is { Untracked: true }).ToList();
            if (untracked.Count == picked.Count) Add("Add to .gitignore", "\uE8F8", () => _ = IgnoreAsync(picked));
            // Out of the tree only (Crew's, kept for the repo): the file stays, git and the search still see it.
            if (picked.All(HiddenByHand)) // what hid them: themselves, or a folder they're in
                Add("Unhide", "\uE7B3", () => SetHidden(_hidden.Where(h => picked.Any(p => p == h || RepoFileOps.Within(p, h))).ToList(), hide: false));
            else Add("Hide", "\uED1A", () => SetHidden(picked, hide: true));
            Line();
        }
        if (path is not null && folder)
        {
            Add("Expand all inside", "\uE740", () =>
            {
                _openDirs.Add(path);
                _openDirs.UnionWith(_folderPaths.Where(f => RepoFileOps.Within(f, path)));
                ShowDir();
            });
        }
        Add("Refresh", "\uE72C", () => _ = LoadDirAsync());
        if (path is null)
        {
            Add("Collapse all", "\uE73F", CollapseAll);
            Add("Expand all", "\uE740", ExpandAll);
        }
        if (_undo.Count > 0) Add("Undo", "\uE7A7", () => _ = UndoAsync(), "Ctrl+Z");
        while (menu.Items.Count > 0 && menu.Items[^1] is MenuFlyoutSeparator) menu.Items.RemoveAt(menu.Items.Count - 1);
        menu.ShowAt(at, new FlyoutShowOptions { Position = where });
    }

    // ---- New, rename, duplicate, delete ------------------------------------------------------------------------------

    /// <summary>Where New file and New folder go: the folder picked (or the picked file's), else the open file's, else the top.</summary>
    private string NewTarget() => _sel.Count > 0 ? TargetFolder() : _activeTab is { Diff: false } t && t.Repo == _repo ? RepoFileOps.Parent(t.Path) : "";

    /// <summary>Ctrl+N anywhere on the tab while Files shows (the tree, its toolbar, the tabs): a new file.</summary>
    private void NewFileKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.N || !Down(VirtualKey.Control) || Down(VirtualKey.Shift) || Down(VirtualKey.Menu) || !FilesShown || FindOpen) return;
        if (InlineRename.IsBox(e.OriginalSource)) return; // a name being typed in a row: Ctrl+N doesn't open New file
        e.Handled = true;
        NewFileByKey();
    }

    /// <summary>A new file from Ctrl+N (the window's key, or the editor's page saying so): in the tree, else its box in the middle of the page.</summary>
    private void NewFileByKey()
    {
        if (!FilesShown || FindOpen || _newByKey) return;
        NewItem(NewTarget(), folder: false, at: null);
    }

    /// <summary>
    /// A new file or folder. With the tree on screen it's made at once with a default name (a file: the time,
    /// 2026-12-21_14-32-05.txt; a folder: New folder) and its name turns into a box in its row, the whole name picked, as
    /// Explorer and VS Code do: Enter renames it, Esc keeps the default. A file then opens in a tab. Without the tree
    /// (the column folded) the name box asks first.
    /// </summary>
    /// <param name="at">The button or row that asked; null: a key did (Ctrl+N), and the box opens in the middle of the page.</param>
    private void NewItem(string into, bool folder, FrameworkElement? at)
    {
        if (_repo.Length == 0) return;
        if (FilesShown && _leftPanel.Visibility == Visibility.Visible) { _ = NewInTreeAsync(into, folder); return; }
        var repo = _repo;
        var box = new NameBox(folder ? "New folder" : "New file", folder ? "Folder name" : "File name", "Create", RepoFileOps.NameProblem)
        {
            Note = "In " + (into.Length == 0 ? Name(_repo) : into) + (folder ? "" : " · a/b.txt makes folders"),
        };
        // A file needs no name: nothing typed makes "2026-12-21_14-32-05.txt" (-2, -3… if it's there), the placeholder says which.
        bool Taken(string name) => RepoFileOps.Full(repo, RepoFileOps.Join(into, name)) is var full && (File.Exists(full) || Directory.Exists(full));
        if (!folder) box.Blank = () => RepoFileOps.NewFileName("", DateTime.Now, Taken);
        box.Done = async name =>
        {
            var rel = RepoFileOps.Join(into, folder ? name.Trim().Trim('/') : RepoFileOps.NewFileName(name, DateTime.Now, Taken));
            try
            {
                var made = await Task.Run(() => folder ? RepoFileOps.NewFolder(_repo, rel) : RepoFileOps.NewFile(_repo, rel));
                _undo.Push([made]);
                OpenParents(rel);
                if (folder) _openDirs.Add(rel);
                await LoadDirAsync();
                Pick([rel]);
                _anchor = rel;
                _dirTree.BringIntoView(rel);
                if (!folder) await OpenTabAsync(rel, focus: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                Toast(_root, First(ex.Message), error: true);
            }
        };
        if (at is not null) { box.ShowAt(at); return; }
        _newByKey = true;
        box.Flyout.Closed += (_, _) => _newByKey = false;
        box.ShowCentred(_root);
    }

    private async Task NewInTreeAsync(string into, bool folder)
    {
        var repo = _repo;
        bool Taken(string name) => RepoFileOps.Full(repo, RepoFileOps.Join(into, name)) is var full && (File.Exists(full) || Directory.Exists(full));
        var rel = RepoFileOps.Join(into, folder ? RepoFileOps.NewFolderName(Taken) : RepoFileOps.NewFileName("", DateTime.Now, Taken));
        try
        {
            var made = await Task.Run(() => folder ? RepoFileOps.NewFolder(repo, rel) : RepoFileOps.NewFile(repo, rel));
            _undo.Push([made]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Toast(_root, First(ex.Message), error: true);
            return;
        }
        if (repo != _repo) return;
        OpenParents(rel);
        await LoadDirAsync();
        if (repo != _repo) return;
        Rename(rel, wholeName: true, ended: named => { if (!folder && repo == _repo) _ = OpenTabAsync(named, focus: true); });
    }

    /// <summary>
    /// Renames a file or folder in place, in its row (F2, the right-click menu, a file tab's menu): its folders opened
    /// and the row scrolled into view first, a filter that leaves it out cleared. When the row can't show (hidden by
    /// hand, ignored under Hide ignored, the branches column folded) the name box asks, at <paramref name="from"/>.
    /// </summary>
    /// <param name="wholeName">The whole name picked, extension too (a new file or folder, named for the first time).</param>
    /// <param name="ended">Once it's over, with the path it has then (renamed or not).</param>
    private void Rename(string path, FrameworkElement? from = null, bool wholeName = false, Action<string>? ended = null)
    {
        if (_repo.Length == 0) return;
        var repo = _repo;
        var now = path;
        async Task<bool> To(string typed)
        {
            if (!await RenameAsync(repo, path, typed)) return false;
            now = RepoFileOps.Join(RepoFileOps.Parent(path), typed);
            return true;
        }
        var over = false;
        void End() { if (over) return; over = true; ended?.Invoke(now); }
        if (FilesShown && _leftPanel.Visibility == Visibility.Visible)
        {
            if (!_dirTree.Order.Any(o => o.Path == path))
            {
                if (Filtering) { _changedOnly = false; _dirFilter.Text = ""; }
                OpenParents(path);
                ShowDir();
            }
            Pick([path]);
            _anchor = path;
            if (_dirTree.Rename(path, To, RenameProblem, _dirScroll, wholeName, End)) return;
        }
        var name = RepoFileOps.NameOf(path);
        var box = new NameBox("Rename", "New name", "Rename", RenameProblem);
        var doing = false;
        box.Done = async typed => { doing = true; if (InPlaceName.Typed(name, typed) is { } to) await To(to); End(); };
        if (ended is not null) box.Flyout.Closed += (_, _) => AfterPointerEvent(() => { if (!doing) End(); });
        box.ShowAt(from ?? _dirTree.ElementOf(path) ?? (FrameworkElement)_dirScroll, name,
            wholeName ? (0, name.Length) : InPlaceName.Pick(name, keepExtension: !IsFolder(path)));
    }

    private static string? RenameProblem(string name) => name.Contains('/') ? "No / in a name." : RepoFileOps.NameProblem(name);

    /// <summary>Renames in the folder (false: it couldn't, the toast says why); open files and picks follow, Ctrl+Z undoes it.</summary>
    private async Task<bool> RenameAsync(string repo, string path, string typed)
    {
        try
        {
            var change = await Task.Run(() => RepoFileOps.Rename(repo, path, typed));
            if (repo != _repo) return true;
            _undo.Push([change]);
            var to = RepoFileOps.Join(RepoFileOps.Parent(path), typed);
            Moved(path, to); // the picks too
            if (_anchor == path) _anchor = to;
            _ = ShowRenamedAsync(to);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Toast(_root, First(ex.Message), error: true);
            return false;
        }
    }

    /// <summary>The folder read again: only the renamed row is new (its path changed), kept in view while it's the one picked.</summary>
    private async Task ShowRenamedAsync(string to)
    {
        await LoadDirAsync();
        if (_sel.Count == 1 && _sel[0] == to) _dirTree.BringIntoView(to, center: false); // not when a click away picked another
    }

    private async Task DuplicateAsync(string path) => await MoveOrCopyAsync([FullOf(path)], RepoFileOps.Parent(path), copy: true, said: null);

    /// <summary>Deletes to the Recycle Bin, asked first at the row (<paramref name="at"/>; the last picked row for the Delete key).</summary>
    private async Task DeleteAsync(IReadOnlyList<string> paths, FrameworkElement? at = null, Point? where = null)
    {
        if (paths.Count == 0) return;
        var name = RepoFileOps.NameOf(paths[0]);
        var unsaved = OpenTabs(t => paths.Any(p => RepoFileOps.Within(t.Path, p)) && t.Dirty).Any();
        var body = (paths.Count == 1 ? $"{name} goes to the Recycle Bin." : $"{paths.Count} items go to the Recycle Bin.")
            + (unsaved ? " Unsaved changes in open files are lost." : "");
        var anchor = at is { XamlRoot: not null } ? at : RowFor(paths[^1]);
        if (!await InlineConfirm.AtAsync(anchor, paths.Count == 1 ? $"Delete {name}?" : $"Delete {paths.Count} items?", "Delete", body,
                paths.Count > 1 ? paths : null, where: at is null ? null : where)) return;
        var gone = 0;
        foreach (var p in paths)
        {
            try
            {
                await Task.Run(() => RecycleBin.Send(FullOf(p)));
                gone++;
                foreach (var tab in OpenTabs(t => RepoFileOps.Within(t.Path, p)).ToList()) await CloseTabAsync(tab, ask: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Toast(_root, First(ex.Message), error: true);
            }
        }
        Pick([]);
        await LoadDirAsync();
        if (gone > 0) Toast(_root, gone == 1 ? $"{name} is in the Recycle Bin." : $"{gone} items are in the Recycle Bin.");
    }

    private async Task IgnoreAsync(IReadOnlyList<string> paths)
    {
        try
        {
            var added = await Task.Run(() => RepoFileOps.AddToGitignore(_repo, paths.Select(p => (p, IsFolder(p)))));
            Toast(_root, added == 0 ? ".gitignore has them already." : $"Added {added} line{(added == 1 ? "" : "s")} to .gitignore.");
            await LoadDirAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Toast(_root, First(ex.Message), error: true);
        }
    }

    // ---- Cut, copy, paste, drag --------------------------------------------------------------------------------------

    /// <summary>Puts the picked rows on the clipboard as files (Explorer can paste them too), cut ones faded.</summary>
    private async Task ClipAsync(bool cut)
    {
        var full = _sel.Select(FullOf).ToList();
        if (full.Count == 0) return;
        _clip = (full, cut);
        _dirTree.Dim(cut ? _sel : []);
        var package = new DataPackage { RequestedOperation = cut ? DataPackageOperation.Move : DataPackageOperation.Copy };
        package.SetText(string.Join(Environment.NewLine, full));
        var items = await StorageItemsAsync(full);
        if (items.Count > 0) package.SetStorageItems(items, readOnly: !cut);
        try { Clipboard.SetContent(package); }
        catch (Exception ex) { Log.Write("git files: clipboard: " + ex.Message); }
    }

    private static bool ClipHasFiles()
    {
        try { return Clipboard.GetContent().Contains(StandardDataFormats.StorageItems); }
        catch (Exception) { return false; } // another app holds the clipboard
    }

    private static async Task<List<IStorageItem>> StorageItemsAsync(IEnumerable<string> full)
    {
        var items = new List<IStorageItem>();
        foreach (var f in full)
        {
            try { items.Add(Directory.Exists(f) ? await StorageFolder.GetFolderFromPathAsync(f) : await StorageFile.GetFileFromPathAsync(f)); }
            catch (Exception ex) { Log.Write("git files: storage item: " + ex.Message); }
        }
        return items;
    }

    /// <summary>Pastes files from the clipboard (ours, or copied in Explorer) into a folder: a cut moves them.</summary>
    private async Task PasteAsync(string folder)
    {
        if (_repo.Length == 0) return;
        var view = Clipboard.GetContent();
        var paths = new List<string>();
        var cut = false;
        if (view.Contains(StandardDataFormats.StorageItems))
        {
            try
            {
                paths = (await view.GetStorageItemsAsync()).Select(i => i.Path).Where(p => p.Length > 0).ToList();
                cut = view.RequestedOperation.HasFlag(DataPackageOperation.Move);
            }
            catch (Exception ex) { Log.Write("git files: paste: " + ex.Message); }
        }
        if (_clip is { } ours && (paths.Count == 0 || paths.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(ours.Full.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase)))
            (paths, cut) = (ours.Full, ours.Cut);
        if (paths.Count == 0) { Toast(_root, "Nothing to paste: copy files first."); return; }
        await MoveOrCopyAsync(paths, folder, copy: !cut, said: null);
        if (cut)
        {
            _clip = null;
            _dirTree.Dim([]);
            try { Clipboard.Clear(); }
            catch (Exception) { }
        }
    }

    /// <summary>
    /// Moves or copies files and folders (full paths, from the repo or outside it) into a folder of the repo. A name
    /// taken there asks before replacing (the old one goes to the Recycle Bin). Open files follow a move. One undo for
    /// all of it; <paramref name="said"/> toasts what happened with Undo on it (a drag), null says nothing.
    /// </summary>
    private async Task MoveOrCopyAsync(IReadOnlyList<string> sources, string folder, bool copy, string? said)
    {
        var changes = new List<FileChange>();
        foreach (var source in sources)
        {
            var name = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar));
            try
            {
                FileChange? change;
                if (copy) change = await Task.Run(() => RepoFileOps.Copy(_repo, source, folder));
                else
                {
                    var to = Path.Combine(FullOf(folder), name);
                    var taken = !to.Equals(Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase) && (File.Exists(to) || Directory.Exists(to));
                    if (taken && !await ConfirmAsync(_root.XamlRoot, $"Replace {name}?", $"{(folder.Length == 0 ? Name(_repo) : folder)} has a {name} already. It goes to the Recycle Bin.", "Replace", "Skip"))
                        continue;
                    change = await Task.Run(() => RepoFileOps.Move(_repo, source, folder, replace: taken, remove: RecycleBin.Send));
                    if (change is { From: { } from } && RepoFileOps.Rel(_repo, from) is { } fromRel && RepoFileOps.Rel(_repo, change.To) is { } toRel) Moved(fromRel, toRel);
                }
                if (change is not null) changes.Add(change);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Toast(_root, First(ex.Message), error: true);
            }
        }
        if (changes.Count == 0) return;
        _undo.Push(changes);
        OpenParents(RepoFileOps.Join(folder, "x"));
        await LoadDirAsync();
        Pick(changes.Select(c => RepoFileOps.Rel(_repo, c.To)).OfType<string>());
        if (_sel.Count > 0) _dirTree.BringIntoView(_sel[^1]);
        if (said is not null) Toast(_root, said, action: ("Undo", () => _ = UndoAsync()));
    }

    /// <summary>Undoes the last change (a move goes back, something made goes to the Recycle Bin).</summary>
    private async Task UndoAsync()
    {
        if (!_undo.TryPop(out var changes)) return;
        foreach (var c in changes.Reverse())
        {
            try
            {
                await Task.Run(() => RepoFileOps.Undo(c, RecycleBin.Send));
                if (c.From is { } from && RepoFileOps.Rel(_repo, c.To) is { } toRel && RepoFileOps.Rel(_repo, from) is { } fromRel) Moved(toRel, fromRel);
                else if (c.From is null && RepoFileOps.Rel(_repo, c.To) is { } made)
                    foreach (var tab in OpenTabs(t => RepoFileOps.Within(t.Path, made)).ToList()) await CloseTabAsync(tab, ask: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Toast(_root, "Couldn't undo: " + First(ex.Message), error: true);
            }
        }
        await LoadDirAsync();
    }

    /// <summary>A file or folder moved or renamed: its open files, opened folders and picks follow it.</summary>
    private void Moved(string from, string to)
    {
        string Follow(string p) => p.Equals(from, StringComparison.Ordinal) ? to : to + p[from.Length..];
        foreach (var dir in _openDirs.Where(d => RepoFileOps.Within(d, from)).ToList())
        {
            _openDirs.Remove(dir);
            _openDirs.Add(Follow(dir));
        }
        for (var i = 0; i < _sel.Count; i++) if (RepoFileOps.Within(_sel[i], from)) _sel[i] = Follow(_sel[i]);
        foreach (var tab in OpenTabs(t => !t.Diff && RepoFileOps.Within(t.Path, from)).ToList()) RetitleTab(tab, Follow(tab.Path));
        if (_compareWith is { } c && c.Repo == _repo && RepoFileOps.Within(c.Path, from)) _compareWith = (c.Repo, Follow(c.Path));
        Bookmarks.Move(_repo, from, to);
        RunsMoved(from, to);
    }

    private void DragStarting(UIElement sender, DragStartingEventArgs e)
    {
        var full = _dragOther is { } other ? [other] : _sel.Select(FullOf).ToList();
        if (full.Count == 0) { e.Cancel = true; return; }
        _dragFiles = [.. full];
        e.AllowedOperations = DataPackageOperation.Copy; // to Explorer: a copy, never a move out of the repo
        e.Data.RequestedOperation = DataPackageOperation.Copy;
        e.Data.Properties["crew.files"] = string.Join("\n", full);
        e.Data.SetText(string.Join(Environment.NewLine, full));
        e.DragUI.SetContentFromDataPackage();
        var deferral = e.GetDeferral();
        _ = Fill();
        async Task Fill()
        {
            try { if (await StorageItemsAsync(full) is { Count: > 0 } items) e.Data.SetStorageItems(items); }
            finally { deferral.Complete(); }
        }
    }

    /// <summary>A row or the list's empty space as a place to drop files: its folder outlined, opened after a moment.</summary>
    private void DropTarget(UIElement target, Func<DragEventArgs, (string Repo, string Folder)> folderOf)
    {
        target.AllowDrop = true;
        target.DragOver += (_, e) =>
        {
            e.Handled = true;
            var (repo, folder) = folderOf(e);
            var ours = Ours(e.DataView);
            if (ours is not null)
            {
                var into = RepoFileOps.Full(repo, folder);
                var bad = ours.Any(f => (into + Path.DirectorySeparatorChar).StartsWith(f.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    || ours.All(f => string.Equals(Path.GetDirectoryName(f.TrimEnd(Path.DirectorySeparatorChar)), into.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase));
                var copy = e.Modifiers.HasFlag(Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Control);
                if (bad && !copy) { e.AcceptedOperation = DataPackageOperation.None; _dirTree.Target(null); return; }
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = (copy ? "Copy to " : "Move to ") + (folder.Length == 0 ? Name(repo) : RepoFileOps.NameOf(folder));
                e.DragUIOverride.IsGlyphVisible = copy;
            }
            else if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = "Copy to " + (folder.Length == 0 ? Name(repo) : RepoFileOps.NameOf(folder));
            }
            else { e.AcceptedOperation = DataPackageOperation.None; return; }
            if (repo == _repo) { _dirTree.Target(folder); OpenAfterAWhile(folder); }
            else { _dirTree.Target(null); _openOnHover?.Stop(); }
        };
        target.DragLeave += (_, _) => { _dirTree.Target(null); _openOnHover?.Stop(); };
        target.Drop += async (_, e) =>
        {
            e.Handled = true;
            _dirTree.Target(null);
            _openOnHover?.Stop();
            var (repo, folder) = folderOf(e);
            var copy = e.Modifiers.HasFlag(Windows.ApplicationModel.DataTransfer.DragDrop.DragDropModifiers.Control);
            if (Ours(e.DataView) is { } sources)
            {
                _dragFiles = null;
                if (repo != _repo) await OpenRepoLoggedAsync(repo);
                if (repo != _repo) return;
                await MoveOrCopyAsync(sources, folder, copy, (copy ? "Copied " : "Moved ") + Count(sources.Length) + " to " + (folder.Length == 0 ? Name(_repo) : RepoFileOps.NameOf(folder)));
            }
            else if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var deferral = e.GetDeferral();
                List<string> paths;
                try { paths = (await e.DataView.GetStorageItemsAsync()).Select(i => i.Path).Where(p => p.Length > 0).ToList(); }
                finally { deferral.Complete(); }
                if (repo != _repo) await OpenRepoLoggedAsync(repo);
                if (repo != _repo) return;
                await MoveOrCopyAsync(paths, folder, copy: true, "Copied " + Count(paths.Count) + " in");
            }
        };
    }

    /// <summary>The files a drag carries when it started in this list (null: from elsewhere, such as Explorer).</summary>
    private string[]? Ours(DataPackageView view) =>
        _dragFiles ?? (view.Properties.TryGetValue("crew.files", out var v) && v is string s ? s.Split('\n') : null);

    private static string Count(int n) => n == 1 ? "1 item" : $"{n} items";

    /// <summary>A closed folder something is held over opens after a moment, as in Explorer.</summary>
    private void OpenAfterAWhile(string folder)
    {
        if (folder.Length == 0 || _openDirs.Contains(folder) || Filtering) { _openOnHover?.Stop(); return; }
        _openOnHover ??= new DispatcherTimerLite(_root.DispatcherQueue, TimeSpan.FromMilliseconds(700));
        _openOnHover.Start(folder, () =>
        {
            _openDirs.Add(folder);
            ShowDir();
        });
    }

    /// <summary>A one-shot timer for one key: starting it again for the same key keeps it running.</summary>
    private sealed class DispatcherTimerLite(Microsoft.UI.Dispatching.DispatcherQueue queue, TimeSpan after)
    {
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer = queue.CreateTimer();
        private string? _key;

        public void Start(string key, Action run)
        {
            if (_key == key && _timer.IsRunning) return;
            _key = key;
            _timer.Stop();
            _timer.Interval = after;
            _timer.IsRepeating = false;
            _timer.Tick += Tick;
            _timer.Start();
            void Tick(Microsoft.UI.Dispatching.DispatcherQueueTimer t, object o)
            {
                t.Tick -= Tick;
                if (_key == key) run();
            }
        }

        public void Stop()
        {
            _key = null;
            _timer.Stop();
        }
    }
}
