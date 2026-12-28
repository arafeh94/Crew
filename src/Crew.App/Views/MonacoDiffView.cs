using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Handlers;
using Crew.Core.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;

namespace Crew.App.Views;

/// <summary>
/// The code a side of a diff shows, for Ctrl+click: the repo, the commit (empty: the folder's files as they are), what to
/// call it, and whether a file is in the diff (it opens there then, instead of read-only over it).
/// </summary>
internal sealed record CodePlace(string Repo, string Commit, string Where, Func<string, bool> InDiff);

/// <summary>
/// The Diff tab's line view: Monaco's diff editor (the editor in VS Code) in a WebView2, served from the DiffView
/// folder at https://diff.crew/. Monaco draws only the lines on screen and knows every line's height, so a whole file
/// of any size scrolls smoothly, and text selects across lines as in IntelliJ. Crew sends the file, the review
/// threads, the theme and the toolbar's commands as web messages; the page answers with the change position, replies,
/// resolves, @ lookups and the keys Crew handles (see DiffView/src/main.js).
/// The browser closes a minute after the view leaves the screen (its tab closed, the side panel moved on, or another
/// tab picked) and comes back with the same file when it shows again.
/// </summary>
internal sealed class MonacoDiffView
{
    private const string Host = "diff.crew";
    private static readonly TimeSpan IdleClose = TimeSpan.FromMinutes(1);

    private readonly Grid _root = new();
    private readonly DispatcherQueueTimer _idle;
    private WebView2? _web;
    private bool _ready;

    // What the page shows, sent again to a new browser: the file, the threads since, whole file and text size.
    private string? _file;
    private string? _threads;
    private bool _whole;
    private double _font = DiffText.Px;
    private bool _wrapLines = DiffText.Wrap;

    public UIElement Root => _root;

    /// <summary>The colour behind the text, when it isn't a card's (the Database panel's query box).</summary>
    public string? Ground { get; init; }

    /// <summary>Monaco's changes: the one shown (−1: none yet) and how many there are.</summary>
    public event Action<int, int>? Position;
    /// <summary>Reply in a thread (its key, the text).</summary>
    public event Action<string, string>? Reply;
    /// <summary>Edit a comment of your own (its thread's key, its place in the thread, the new text).</summary>
    public event Action<string, int, string>? Edit;
    /// <summary>Resolve a thread (its key).</summary>
    public event Action<string>? Resolve;
    /// <summary>@ typed in a reply: the thread's key, the letters after @, and the request number to answer with.</summary>
    public event Action<string, string, int>? Mention;
    /// <summary>Discuss in a thread: post the reply, then Claude answers (its key, the text).</summary>
    public event Action<string, string>? Discuss;
    /// <summary>A comment of your own (its box's key, base side?, first line, last line, text).</summary>
    public event Action<string, bool, int, int, string>? Comment;

    /// <summary>A hunk of a change under review marked to drop (true) or kept again: the file, and the hunk's lines.</summary>
    public event Action<string, Hunk, bool>? HunkMarked;

    /// <summary>Drop N hunks at the diff's foot: the marked hunks are to be taken back.</summary>
    public event Action? DropHunks;
    /// <summary>The code a side shows (left: the base's), which Ctrl+click looks names up in; null: it looks nowhere.</summary>
    public Func<bool, Task<CodePlace?>>? Place { get; set; }
    /// <summary>Ctrl+click led to another file of this diff: open it at this line (of the branch's version).</summary>
    public event Action<string, int>? OpenFile;
    /// <summary>The code size or the wrapping changed (in this diff or another one).</summary>
    public event Action? Resized;
    /// <summary>A key for Crew pressed in the diff: nextFile or prevFile.</summary>
    public event Action<string>? Key;
    /// <summary>Run with… picked in a file's right-click menu, at this point of the page (where the menu was).</summary>
    public event Action<double, double>? RunWith;
    /// <summary>The browser couldn't start (no WebView2 runtime): the reason.</summary>
    public event Action<string>? Broken;

    public MonacoDiffView()
    {
        _idle = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _idle.Interval = IdleClose;
        _idle.IsRepeating = false;
        _idle.Tick += (_, _) => { if (!_root.IsLoaded) Shut(); };
        _root.Loaded += (_, _) =>
        {
            _idle.Stop();
            DiffText.Changed -= TakeSize; // Loaded can come twice
            DiffText.Changed += TakeSize;
            LanguagesChanged -= TakeLanguages;
            LanguagesChanged += TakeLanguages;
            TakeSize(); // it may have changed in another diff meanwhile
            if (_web is null) Start();
        };
        _root.Unloaded += (_, _) =>
        {
            if (_root.IsLoaded) return;
            DiffText.Changed -= TakeSize;
            LanguagesChanged -= TakeLanguages;
            _idle.Start();
        };
    }

    /// <summary>Shows a file side by side: the base's version on the left, the branch's on the right.</summary>
    /// <param name="commentable">A pull request's diff: a + on a line's gutter writes a comment on it (design C1-C3).</param>
    /// <param name="conflict">A pull request's conflicts (DiffPage.ConflictView): the lines before at each one.</param>
    /// <param name="toThread">The Git tab's commits: a comment goes to Ask AI's thread, not to a pull request.</param>
    /// <param name="review">
    /// A change Ask AI made, under review: Keep · Drop over each hunk (<see cref="HunkMarked"/>, <see cref="DropHunks"/>).
    /// <c>{ dropped: ["oldStart,oldEnd,newStart,newEnd", …], count }</c>: this file's hunks marked, and how many in all.
    /// </param>
    public void Show(string path, string left, string right, string oldText, string newText, bool whole, IReadOnlyList<object> threads, bool commentable = false,
        object? conflict = null, bool toThread = false, object? review = null)
    {
        (_whole, _font, _wrapLines, _threads) = (whole, DiffText.Px, DiffText.Wrap, null);
        _file = Json(new { type = "file", path, left, right, old = oldText, @new = newText, whole, wrap = _wrapLines, fontSize = _font, threads, commentable, conflict, toThread, review });
        Post(_file);
    }

    // ---- The Git tab's Files: open files to edit, viewers, language packs -------------------------------------------

    /// <summary>An open file as the page was last told: sent again to a new browser.</summary>
    private sealed record DocState(string? Text, bool ReadOnly, object? Viewer, object? File, IReadOnlyList<int> Bookmarks);

    private readonly Dictionary<string, DocState> _docs = new(StringComparer.Ordinal);
    /// <summary>Each open file's right-click extras (<see cref="DocTools"/>), sent again to a new browser.</summary>
    private readonly Dictionary<string, (string Run, bool Format, bool FormatOnSave)> _tools = new(StringComparer.Ordinal);
    /// <summary>Each open file's .editorconfig rules (<see cref="DocRules"/>), sent again to a new browser.</summary>
    private readonly Dictionary<string, object> _rules = new(StringComparer.Ordinal);
    private (string Path, string View)? _docOn;
    /// <summary>Where the shown file was last put (a search result), for a browser that starts after it was sent.</summary>
    private object? _docReveal;
    private string? _repoFolder;
    private bool _wrap = true;

    /// <summary>An open file's edits were saved or undone back (false) or it has unsaved ones (true).</summary>
    public event Action<string, bool>? DocDirty;
    /// <summary>Save this file with this text (Ctrl+S, or <see cref="SaveDoc"/>).</summary>
    public event Action<string, string>? DocSave;
    /// <summary>
    /// Ctrl+Alt+L: format this file's text (path, text, the page's version of it, the selected lines [first, last] or
    /// null for the whole file); true when it's Ctrl+S with Format on save, and the page saves once
    /// <see cref="Formatted"/> answers (always answer then, with the text as it was if it couldn't be formatted). The
    /// lines go back with the answer.
    /// </summary>
    public event Action<string, string, int, int[]?, bool>? DocFormat;
    /// <summary>Ctrl+Alt+O: optimize this file's imports (path, text, version); the answer goes back through <see cref="Formatted"/>.</summary>
    public event Action<string, string, int>? DocImports;
    /// <summary>The cursor in the open file: line, column, language, line endings (0 and "": a viewer shows).</summary>
    public event Action<int, int, string, string>? DocCursor;
    /// <summary>The Database panel's box opened (or closed) its suggestions: the view needs room for the list.</summary>
    public event Action<bool>? Suggesting;
    /// <summary>A viewer's link to another file of the repo (path from the top, line or 0).</summary>
    public event Action<string, int>? ViewerOpen;
    /// <summary>
    /// A viewer's change to its own file (a comment kept in a .figcraft): the request, the file's key, its whole new
    /// bytes, and the fingerprint of the bytes it changed (<see cref="ViewerWrites.Fingerprint"/>). Answered with
    /// <see cref="ViewerReply"/>.
    /// </summary>
    public event Action<int, string, byte[], string>? ViewerSaveBytes;
    /// <summary>
    /// A viewer's file beside its own (a .fig's comments): the request, the file's key, the suffix (".comments.json"),
    /// the text, the fingerprint of the copy it changed (<see cref="ViewerWrites.NoFile"/> when there was none). Answered
    /// with <see cref="ViewerReply"/>.
    /// </summary>
    public event Action<int, string, string, string, string>? ViewerSidecar;
    /// <summary>A viewer's export to save where the user picks: the request, a name for it, the bytes. Answered with <see cref="ViewerReply"/>.</summary>
    public event Action<int, string, byte[]>? ViewerSaveAs;
    /// <summary>A viewer's Ask AI: the text goes in the Ask box, not sent.</summary>
    public event Action<string>? ViewerAsk;
    /// <summary>
    /// A database viewer's request (meta.json "database", CrewHandler.sql): the request, the tab's key, the operation
    /// (info, schema, rows, preview, apply, choose) and its arguments. Answered with <see cref="ViewerData"/>.
    /// </summary>
    public event Action<int, string, string, JsonElement>? ViewerSql;
    /// <summary>
    /// An HTTP viewer's request (meta.json "http", CrewHandler.http): the request, the tab's key, the operation (send,
    /// environments) and its arguments. Answered with <see cref="ViewerData"/>.
    /// </summary>
    public event Action<int, string, string, JsonElement>? ViewerHttp;
    /// <summary>The component viewer asked something of a file's project (request, the file's key, op, args): <see cref="ViewerData"/> answers.</summary>
    public event Action<int, string, string, JsonElement>? ViewerComponent;
    /// <summary>A viewer's command picked in the code's menu (Show UML): the tab's key and the command's id.</summary>
    public event Action<string, string>? ViewerCommandPicked;
    /// <summary>Ctrl+Shift+F in an open file: search, starting from the selected text ("" when none).</summary>
    public event Action<string>? Find;
    /// <summary>F11 marked or cleared a line, or a save moved the marks: an open file's bookmarked lines now.</summary>
    public event Action<string, IReadOnlyList<int>>? DocBookmarks;
    /// <summary>Ctrl+Space: the repo's classes and functions matching what's typed ({ name, kind, path }).</summary>
    public Func<string, Task<IReadOnlyList<object>>>? Names { get; set; }
    /// <summary>After <c>module.</c> in an open file: an imported project module's top-level names ({ name, kind, path }), from the first of these files the repo has.</summary>
    public Func<IReadOnlyList<string>, Task<IReadOnlyList<object>>>? ModuleNames { get; set; }

    /// <summary>Ctrl+P in any code view: the window opens its palette (a repository and its branch).</summary>
    public static event Action? SwitcherKey;

    /// <summary>A .sql file's database for its suggestions (tables, columns, foreign keys), by the file's key; null when none.</summary>
    public Func<string, Task<object?>>? SqlSchema { get; set; }

    /// <summary>
    /// Opens a file of the folder, or takes it in again after it changed there: its text in the code view (null: a file
    /// only its viewer shows), its viewer ({ slug, binary, editor } or null; editor: its editor page) with the file's
    /// address ({ url, base, size }), shown as "code", "preview" or "editor" (the viewer's editor page, whose edits go into
    /// the same text the code view edits); <paramref name="reveal"/> ({ line, col, len, focus }) selects a search result;
    /// <paramref name="bookmarks"/> are its bookmarked lines (drawn when the file is first opened).
    /// </summary>
    public void OpenDoc(string path, string? text, bool readOnly, string view, object? viewer, object? file, object? reveal = null, IReadOnlyList<int>? bookmarks = null)
    {
        bookmarks ??= _docs.TryGetValue(path, out var was) ? was.Bookmarks : [];
        _docs[path] = new DocState(text, readOnly, viewer, file, bookmarks);
        _docOn = (path, view);
        _docReveal = reveal;
        Post(Json(new { type = "doc", path, text, readOnly, view, viewer, file, reveal, bookmarks, fontSize = _font }));
    }

    /// <summary>Shows an open file again (another tab picked), as code, its preview or its editor, at a search result if given.</summary>
    public void ShowDoc(string path, string view, object? reveal = null)
    {
        _docOn = (path, view);
        _docReveal = reveal;
        Post(Json(new { type = "docShow", path, view, reveal }));
    }

    public void CloseDoc(string path)
    {
        _docs.Remove(path);
        _tools.Remove(path);
        _rules.Remove(path);
        if (_docOn?.Path == path) _docOn = null;
        Post(Json(new { type = "docClose", path }));
    }

    /// <summary>
    /// A file renamed or moved while open: its edits and place go with it. <paramref name="file"/>: its new place for a
    /// viewer (the same shape OpenDoc's file has), so a viewer showing it reads and saves it under the new name.
    /// </summary>
    public void RenameDoc(string from, string to, object? file = null)
    {
        if (_docs.Remove(from, out var d)) _docs[to] = d;
        if (_rules.Remove(from, out var r)) _rules[to] = r;
        if (_docOn is { } on && on.Path == from) _docOn = (to, on.View);
        Post(Json(new { type = "docRename", from, to, file }));
    }

    /// <summary>
    /// Answers a viewer's request (<see cref="ViewerSaveBytes"/>, <see cref="ViewerSidecar"/>, <see cref="ViewerSaveAs"/>):
    /// done or why not, with a code the page acts on (<see cref="ViewerWrites.Changed"/>); for a Save as, whether it was
    /// saved (false: cancelled) and the file's name.
    /// </summary>
    public void ViewerReply(int req, bool ok, string? error = null, bool saved = false, string? name = null, string? code = null)
        => Post(Json(new { type = "viewerReply", req, ok, error, saved, name, code }));

    /// <summary>Answers a <see cref="ViewerSql"/> request: its data, or why not.</summary>
    public void ViewerData(int req, bool ok, object? data, string? error = null) => Post(Json(new { type = "viewerReply", req, ok, error, data }));

    /// <summary>Runs a viewer's command (meta.json "commands") in the tab's viewer: the page hears it once it's ready.</summary>
    public void ViewerCommand(string key, string id) => Post(Json(new { type = "viewerCommand", path = key, id }));

    /// <summary>
    /// Asks the page for the file's text to save (it answers with <see cref="DocSave"/>). <paramref name="asKey"/>: the
    /// user's Save, as the page's Ctrl+S (formatted first with Format on save); without, never formatted.
    /// </summary>
    public void SaveDoc(string path, bool asKey = false) => Post(Json(new { type = asKey ? "docSaveKey" : "docSaveNow", path }));

    /// <summary>F10 in an open file: who last changed its lines is asked for (<see cref="ShowBlame"/> answers).</summary>
    public event Action<string>? Blame;
    /// <summary>F10 again: the file's annotations are off.</summary>
    public event Action<string>? BlameOff;
    /// <summary>A blamed line's card: Show commit, Copy hash or Why this change? (the file, the commit, "show", "copy" or "why").</summary>
    public event Action<string, string, string>? BlameCommit;

    /// <summary>Why this change? on a blamed line: the file, the commit and the line.</summary>
    public event Action<string, string, int>? WhyLine;

    /// <summary>
    /// The editor's Ask AI, Fix this or Write a test on a selection (spec 4): the action, the file (an open file's
    /// key when <c>File</c>, else the diff's path), the first and last line, the text and its language.
    /// </summary>
    public event Action<SelectionAsk>? AskSelection;

    public sealed record SelectionAsk(string Action, string Path, bool File, int From, int To, string Text, string Language);

    /// <summary>A local conflict decided (spec 6): the diff's path, the conflict (from 0), claude/ours/theirs/edit and an edit's text.</summary>
    public event Action<string, int, string, string>? ConflictDecided;

    /// <summary>The file's blame, beside its line numbers (null: none).</summary>
    public void ShowBlame(string path, object? blame) => Post(Json(new { type = "docBlame", path, blame }));

    /// <summary>Formats the file (the Format button): the page sends its text as Ctrl+Alt+L does.</summary>
    public void FormatDoc(string path) => Post(Json(new { type = "docFormatNow", path }));

    /// <summary>An open file as the editor has it: its text (edits not saved yet included), the selection and the cursor (offsets in that text; -1 when it isn't the file on screen).</summary>
    public sealed record DocSelection(string Text, int Start, int End, int Cursor);

    private readonly Dictionary<int, TaskCompletionSource<DocSelection?>> _selAsks = [];
    private int _selReq;

    /// <summary>The file's text, selection and cursor in the editor (a .sql run takes the selection, else the statement at the cursor); null when the page doesn't have it.</summary>
    public async Task<DocSelection?> SelectionAsync(string path)
    {
        if (!_ready) return null;
        var req = ++_selReq;
        var done = new TaskCompletionSource<DocSelection?>();
        _selAsks[req] = done;
        Post(Json(new { type = "docSel", path, req }));
        var first = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        _selAsks.Remove(req);
        return first == done.Task ? done.Task.Result : null;
    }

    /// <summary>
    /// What the file's right-click menu offers: Run or Run Tests (<paramref name="run"/> "run", "test" or ""), Format
    /// Document ("query": the Database panel's box, which Ctrl+Enter runs too); <paramref name="formatOnSave"/>: Ctrl+S formats it first (Project settings → Format on save).
    /// </summary>
    public void DocTools(string path, string run, bool format, bool formatOnSave = false)
    {
        _tools[path] = (run, format, formatOnSave);
        Post(Json(new { type = "docTools", path, run, format, formatOnSave }));
    }

    /// <summary>
    /// The file's own editing rules from .editorconfig ({ indentStyle, indentSize, tabWidth, endOfLine,
    /// trimTrailingWhitespace, insertFinalNewline, maxLineLength }): its indent, a new file's line ends, what a save
    /// tidies, the ruler.
    /// </summary>
    public void DocRules(string path, object rules)
    {
        _rules[path] = rules;
        Post(Json(new { type = "docRules", path, rules }));
    }

    /// <summary>
    /// The answer to <see cref="DocFormat"/> or <see cref="DocImports"/>: the text, applied as one undoable edit unless
    /// typed on since (null: nothing to apply, it failed or nothing changed). <paramref name="lines"/>: the request's own
    /// (a selection's, from DocFormat), so only their changes apply; null for the whole file (always for Optimize
    /// Imports). With <paramref name="save"/> the page saves the file after it (Format on save). Every format is
    /// answered: the page sends the next one only then.
    /// </summary>
    public void Formatted(string path, string? text, int version, int[]? lines = null, bool save = false) =>
        Post(Json(new { type = "docFormatted", path, text, version, lines, save }));

    /// <summary>The file wasn't written (an error, or the user kept the folder's version): auto-save waits for Ctrl+S.</summary>
    public void SaveFailed(string path) => Post(Json(new { type = "docSaveFailed", path }));

    /// <summary>The file was written with the text the page sent last.</summary>
    public void SavedDoc(string path, string text)
    {
        if (_docs.TryGetValue(path, out var d)) _docs[path] = d with { Text = text };
        Post(Json(new { type = "docSaved", path }));
    }

    public void WrapDocs(bool on) => Post(Json(new { type = "docWrap", on = _wrap = on }));

    /// <summary>
    /// The repo whose files viewers read (https://repo.crew/&lt;path&gt;): set when the Files tab shows another repo.
    /// </summary>
    public void ServeRepo(string? folder)
    {
        if (_repoFolder == folder) return;
        _repoFolder = folder;
        if (_web?.CoreWebView2 is { } core) MapRepo(core);
    }

    private void MapRepo(CoreWebView2 core)
    {
        try { core.ClearVirtualHostNameToFolderMapping(RepoHost); }
        catch (Exception) { } // none yet
        if (_repoFolder is { } f && Directory.Exists(f))
            core.SetVirtualHostNameToFolderMapping(RepoHost, f, CoreWebView2HostResourceAccessKind.Allow);
    }

    private const string RepoHost = "repo.crew", HandlersHost = "handlers.crew";

    /// <summary>Where the installed file handlers are (https://handlers.crew/&lt;slug&gt;/): set once at start.</summary>
    public static string? HandlersRoot { get; set; }

    /// <summary>The installed language packs, for every code view (the Diff tab's too): the "languages" message.</summary>
    private static string _languages = Json(new { type = "languages", packs = Array.Empty<object>() });
    private static event Action? LanguagesChanged;

    public static void SetLanguages(IReadOnlyList<object> packs)
    {
        _languages = Json(new { type = "languages", packs });
        LanguagesChanged?.Invoke();
    }

    private void TakeLanguages() => Post(_languages);

    /// <summary>The open file's threads changed: new and changed cards are drawn, the rest (and replies being typed) stay.</summary>
    public void SetThreads(IReadOnlyList<object> threads, bool commentable = false)
    {
        var json = Json(new { type = "threads", threads, commentable });
        if (json == _threads && _ready) return; // the same cards again: the page has them
        Post(_threads = json);
    }

    /// <summary>A comment of your own went up: its box closes (the thread comes with the next threads).</summary>
    public void Posted(string key) => Post(Json(new { type = "posted", key }));

    /// <summary>How many hunks of the change under review are marked to drop, in all its files (0 hides the foot).</summary>
    public void ReviewCount(int count) => Post(Json(new { type = "reviewCount", count }));

    public void SetWhole(bool on)
    {
        _whole = on;
        Post(Json(new { type = "whole", on }));
    }

    /// <summary>The code size and wrapping as they are now (<see cref="DiffText"/>), in place: the file isn't sent again.</summary>
    private void TakeSize()
    {
        if (_wrapLines != DiffText.Wrap)
        {
            _wrapLines = DiffText.Wrap;
            Post(Json(new { type = "wrap", on = _wrapLines }));
            Resized?.Invoke();
        }
        if (_font == DiffText.Px) return;
        _font = DiffText.Px;
        Post(Json(new { type = "fontSize", px = _font }));
        Resized?.Invoke();
    }

    /// <summary>Next (+1) or previous (−1) change.</summary>
    public void Jump(int by) => Post(Json(new { type = "jump", by }));

    /// <summary>The people matching an @ in a reply.</summary>
    public void Mentions(string thread, int req, IReadOnlyList<string> list) => Post(Json(new { type = "mentions", thread, req, list }));

    /// <summary>A reply or resolve didn't go through: its buttons work again.</summary>
    public void Failed(string thread) => Post(Json(new { type = "failed", thread }));

    private static readonly CodeLookup Lookup = new(new ProcessGitRunner());

    /// <summary>Answers a lookup from the page (null: nothing found, or the diff shows no repo's code).</summary>
    private async void Answer(int req, string what, string name, bool left, Func<CodePlace, Task<object?>> find)
    {
        object? found = null;
        try
        {
            if (CodeLookup.IsName(name) && Place is { } ask && await ask(left) is { } place)
            {
                found = await Task.Run(() => find(place));
                Log.Write($"diff view: {what} of {name} in {place.Where}: {(found is null ? "none" : "found")}");
            }
        }
        catch (Exception ex) { Log.Write($"diff view: {what} of {name}: {ex.Message}"); }
        Post(Json(new { type = "definition", req, found }));
    }

    /// <summary>Ctrl+hover or Ctrl+click on a name: the best match for its definition, with that file's text to show.</summary>
    private static async Task<object?> DefinitionAsync(CodePlace p, string name, string from, string imports, string before)
    {
        var receiver = CodeLookup.Receiver(before);
        var hits = Lookup.FindAsync(p.Repo, p.Commit, name, from, imports, CancellationToken.None, receiver);
        // A setting or a constant: where its class or module sets it, before a def that only shares its name.
        if ((await Lookup.ValueAsync(p.Repo, p.Commit, name, from, imports, receiver, CancellationToken.None) ?? (await hits).FirstOrDefault()) is not { } hit) return null;
        var texts = await Lookup.TextsAsync(p.Repo, p.Commit, [hit.Path], CancellationToken.None);
        return texts.TryGetValue(hit.Path, out var text) ? new { path = hit.Path, line = hit.Line, text, inDiff = p.InDiff(hit.Path), where = p.Where } : null;
    }

    /// <summary>The same in a Rust file, by what the name means where it is (this file's own is answered with its line only).</summary>
    private static async Task<object?> RustDefinitionAsync(CodePlace p, string from, string source, int line, int column)
    {
        if (await Lookup.RustAsync(p.Repo, p.Commit, from, source, line, column, CancellationToken.None) is not { } hit) return null;
        if (hit.Path == from) return new { path = hit.Path, line = hit.Line, text = "", inDiff = p.InDiff(hit.Path), where = p.Where };
        var texts = await Lookup.TextsAsync(p.Repo, p.Commit, [hit.Path], CancellationToken.None);
        return texts.TryGetValue(hit.Path, out var text) ? new { path = hit.Path, line = hit.Line, text, inDiff = p.InDiff(hit.Path), where = p.Where } : null;
    }

    /// <summary>Ctrl+click on a definition: where it's used, file by file, with each file's text to show.</summary>
    private static async Task<object?> FilesOfAsync(CodePlace p, IReadOnlyList<CodeHit> hits)
    {
        if (hits.Count == 0) return null;
        var files = hits.GroupBy(h => h.Path).ToList();
        var texts = await Lookup.TextsAsync(p.Repo, p.Commit, files.Select(f => f.Key).ToList(), CancellationToken.None);
        return new
        {
            files = files.Where(f => texts.ContainsKey(f.Key))
                .Select(f => new { path = f.Key, text = texts[f.Key], inDiff = p.InDiff(f.Key), where = p.Where, lines = f.Select(h => h.Line).ToList() }).ToList(),
        };
    }

    /// <summary>
    /// Alt+Enter: what can be done at the caret. In code being edited, the imports that bring in <paramref name="name"/>
    /// from where the repo defines it (the page sends it only when this file doesn't define it); for the word the caret
    /// is on in <paramref name="line"/>, Windows' spelling fixes and Add to dictionary (words people write only, not
    /// code: <see cref="Words.IsProse"/>).
    /// </summary>
    private async void AnswerFixes(int req, string line, int caret, string name, bool left, string from, string text)
    {
        var items = new List<object>();
        object? word = null;
        try
        {
            if (text.Length > 0 && CodeLookup.IsName(name) && ImportFix.Handles(from) && Place is { } ask && await ask(left) is { } place)
            {
                var hits = await Task.Run(() => Lookup.FindAsync(place.Repo, place.Commit, name, from, text, CancellationToken.None));
                foreach (var hit in hits.Where(h => h.Path != from).DistinctBy(h => h.Path).Take(3))
                    if (ImportFix.For(name, hit.Path, hit.Text, from, text) is { } fix)
                        items.Add(new { kind = "import", label = fix.Label, line = fix.Line, text = fix.Text, replace = fix.Replace });
            }
            if (Words.At(line, caret) is { } span && Words.IsProse(line, span))
            {
                var spelled = span.Of(line);
                word = new { start = span.Start, length = span.Length };
                if (await Spelling.SuggestAsync(spelled) is { } fixes)
                {
                    items.AddRange(fixes.Select(f => (object)new { kind = "spell", label = f, with = f }));
                    items.Add(new { kind = "learn", label = $"Add \u201C{spelled}\u201D to dictionary", word = spelled });
                }
            }
        }
        catch (Exception ex) { Log.Write($"diff view: fixes at {from}: {ex.Message}"); }
        Post(Json(new { type = "fixes", req, word, items }));
    }

    private async void AnswerSqlSchema(int req, string key)
    {
        object? schema = null;
        try { if (SqlSchema is { } read) schema = await read(key); }
        catch (Exception ex) { Log.Write("diff view: sql schema: " + ex.Message); }
        Post(Json(new { type = "sqlSchema", req, schema }));
    }

    private async void AnswerNames(int req, string prefix)
    {
        IReadOnlyList<object> list = [];
        try { if (Names is { } names && prefix.Length > 0) list = await names(prefix); }
        catch (Exception ex) { Log.Write("diff view: names: " + ex.Message); }
        Post(Json(new { type = "names", req, list }));
    }

    private async void AnswerModuleNames(int req, IReadOnlyList<string> files)
    {
        IReadOnlyList<object> list = [];
        try { if (ModuleNames is { } names && files.Count > 0) list = await names(files); }
        catch (Exception ex) { Log.Write("diff view: module names: " + ex.Message); }
        Post(Json(new { type = "moduleNames", req, list }));
    }

    /// <summary>Puts the cursor on a line of the file just shown (and unfolds it), as Ctrl+click lands on a definition.</summary>
    public void Reveal(int line, bool left) => Post(Json(new { type = "reveal", line, left }));

    private static string Json(object o) => JsonSerializer.Serialize(o);

    private static byte[]? Base64(string data)
    {
        try { return Convert.FromBase64String(data); }
        catch (FormatException) { return null; }
    }

    private void Post(string json)
    {
        if (!_ready || _web?.CoreWebView2 is not { } core) return; // sent with the rest once the page is ready
        try { core.PostWebMessageAsJson(json); }
        catch (Exception ex) { Log.Write("diff view: post: " + ex.Message); }
    }

    private async void Start()
    {
        var web = _web = new WebView2 { DefaultBackgroundColor = Theme.Parse(Ground ?? Theme.Current.Card) };
        _ready = false;
        web.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(WheelSeen), handledEventsToo: true);
        _root.Children.Insert(0, web);
        try
        {
            var env = await WidgetHost.Instance.EnvironmentAsync();
            await web.EnsureCoreWebView2Async(env);
            if (_web != web) { web.Close(); return; } // closed while starting
            var core = web.CoreWebView2;
            var s = core.Settings;
            s.AreDevToolsEnabled = false;
            // Monaco has its own menu (Copy, Find…, the AI group); the comment boxes get the browser's, with the AI group at the top.
            s.AreDefaultContextMenusEnabled = true;
            s.IsZoomControlEnabled = false; // Ctrl + wheel and Ctrl +/− size the code through Crew (DiffText)
            s.AreBrowserAcceleratorKeysEnabled = false; // no reload, print or the browser's find bar; copy still works
            s.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "DiffView"), CoreWebView2HostResourceAccessKind.Allow);
            if (HandlersRoot is { } handlers)
            {
                Directory.CreateDirectory(handlers);
                core.SetVirtualHostNameToFolderMapping(HandlersHost, handlers, CoreWebView2HostResourceAccessKind.Allow);
            }
            MapRepo(core);
            TextAssistUi.AttachWeb(web, core, onlyText: true);
            core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.WebMessageReceived += (_, e) => Received(web, e.WebMessageAsJson);
            await AskKey.WatchAsync(core);
            core.ProcessFailed += (_, e) =>
            {
                Log.Write($"diff view: browser {e.ProcessFailedKind}");
                if (_web == web && e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                {
                    Shut();
                    if (_root.IsLoaded) Start();
                }
            };
            core.Navigate($"https://{Host}/index.html");
        }
        catch (Exception ex)
        {
            Log.Write("diff view: couldn't start: " + ex.Message);
            Broken?.Invoke(ex.Message);
        }
    }

    /// <summary>Closes the browser; the view starts a new one when it shows again.</summary>
    private void Shut()
    {
        if (_web is not { } web) return;
        _web = null;
        _ready = false;
        _root.Children.Remove(web);
        try { web.Close(); }
        catch (Exception ex) { Log.Write("diff view: close: " + ex.Message); }
    }

    private void Received(WebView2 web, string json)
    {
        if (web != _web) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            string S(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            int I(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
            bool B(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            switch (S("type"))
            {
                case "ready":
                    _ready = true;
                    Post(ThemeMessage());
                    Post(_languages);
                    if (_file is not null)
                    {
                        Post(_file);
                        if (_threads is not null) Post(_threads);
                        Post(Json(new { type = "whole", on = _whole }));
                        Post(Json(new { type = "wrap", on = _wrapLines }));
                        Post(Json(new { type = "fontSize", px = _font }));
                    }
                    if (_docs.Count > 0)
                    {
                        // A new browser: the open files as last saved or read (edits not saved were in the old one).
                        if (!_wrap) Post(Json(new { type = "docWrap", on = false }));
                        foreach (var (path, d) in _docs)
                            if (path != _docOn?.Path) Post(Json(new { type = "doc", path, text = d.Text, readOnly = d.ReadOnly, view = "code", viewer = d.Viewer, file = d.File, bookmarks = d.Bookmarks, fontSize = _font }));
                        if (_docOn is { } on && _docs.TryGetValue(on.Path, out var shown))
                            Post(Json(new { type = "doc", path = on.Path, text = shown.Text, readOnly = shown.ReadOnly, view = on.View, viewer = shown.Viewer, file = shown.File, bookmarks = shown.Bookmarks, reveal = _docReveal, fontSize = _font }));
                        foreach (var (path, (run, format, formatOnSave)) in _tools)
                            if (_docs.ContainsKey(path)) Post(Json(new { type = "docTools", path, run, format, formatOnSave }));
                        foreach (var (path, rules) in _rules)
                            if (_docs.ContainsKey(path)) Post(Json(new { type = "docRules", path, rules }));
                    }
                    break;
                case "docDirty": DocDirty?.Invoke(S("path"), B("dirty")); break;
                case "docSave": DocSave?.Invoke(S("path"), S("text")); break;
                case "docFormat":
                {
                    var lines = m.TryGetProperty("lines", out var l) && l.ValueKind == JsonValueKind.Array && l.GetArrayLength() == 2
                        && l[0].ValueKind == JsonValueKind.Number && l[1].ValueKind == JsonValueKind.Number
                            ? new[] { l[0].GetInt32(), l[1].GetInt32() } : null;
                    DocFormat?.Invoke(S("path"), S("text"), I("version"), lines, B("save"));
                    break;
                }
                case "docImports": DocImports?.Invoke(S("path"), S("text"), I("version")); break;
                case "blame": Blame?.Invoke(S("path")); break;
                case "blameOff": BlameOff?.Invoke(S("path")); break;
                case "blameCommit" when S("action") == "why": WhyLine?.Invoke(S("path"), S("hash"), I("line")); break;
                case "blameCommit": BlameCommit?.Invoke(S("path"), S("hash"), S("action")); break;
                case "conflictDecide": ConflictDecided?.Invoke(S("path"), I("spot"), S("choice"), S("text")); break;
                case "askSelection": AskSelection?.Invoke(new SelectionAsk(S("action"), S("path"), B("file"), I("from"), I("to"), S("text"), S("language"))); break;
                case "suggesting": Suggesting?.Invoke(B("on")); break;
                case "docCursor": DocCursor?.Invoke(I("line"), I("col"), S("lang"), S("eol")); break;
                case "viewerOpen": ViewerOpen?.Invoke(S("path"), I("line")); break;
                case "viewerSaveBytes":
                    if (ViewerSaveBytes is null || Base64(S("data")) is not { } saved) ViewerReply(I("req"), false, "This file can't be changed here.");
                    else ViewerSaveBytes(I("req"), S("path"), saved, S("base"));
                    break;
                case "viewerSidecar":
                    if (ViewerSidecar is null) ViewerReply(I("req"), false, "This file can't be changed here.");
                    else ViewerSidecar(I("req"), S("path"), S("suffix"), S("text"), S("base"));
                    break;
                case "viewerSaveAs":
                    if (ViewerSaveAs is null || Base64(S("data")) is not { } export) ViewerReply(I("req"), false, "It can't be saved from here.");
                    else ViewerSaveAs(I("req"), S("name"), export);
                    break;
                case "viewerAsk": ViewerAsk?.Invoke(S("text")); break;
                case "viewerSql":
                    if (ViewerSql is null) ViewerData(I("req"), false, null, "This file has no database here.");
                    else ViewerSql(I("req"), S("path"), S("op"), m.TryGetProperty("args", out var sqlArgs) ? sqlArgs.Clone() : default);
                    break;
                case "viewerHttp":
                    if (ViewerHttp is null) ViewerData(I("req"), false, null, "Crew can't send requests from here.");
                    else ViewerHttp(I("req"), S("path"), S("op"), m.TryGetProperty("args", out var httpArgs) ? httpArgs.Clone() : default);
                    break;
                case "viewerComponent":
                    if (ViewerComponent is null) ViewerData(I("req"), false, null, "Components can't be previewed here.");
                    else ViewerComponent(I("req"), S("path"), S("op"), m.TryGetProperty("args", out var componentArgs) ? componentArgs.Clone() : default);
                    break;
                case "viewerCommandPicked": ViewerCommandPicked?.Invoke(S("path"), S("id")); break;
                case "viewerTiming": Log.Write("timing: " + ViewerWrites.Line(S("text"))); break;
                case "find": Find?.Invoke(S("text")); break;
                case "bookmarks":
                {
                    var lines = m.TryGetProperty("lines", out var l) && l.ValueKind == JsonValueKind.Array
                        ? l.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToList() : [];
                    var key = S("path");
                    if (_docs.TryGetValue(key, out var d)) _docs[key] = d with { Bookmarks = lines };
                    DocBookmarks?.Invoke(key, lines);
                    break;
                }
                case "names": AnswerNames(I("req"), S("prefix")); break;
                case "sqlSchema": AnswerSqlSchema(I("req"), S("path")); break;
                case "moduleNames":
                    AnswerModuleNames(I("req"), m.TryGetProperty("files", out var fs) && fs.ValueKind == JsonValueKind.Array
                        ? fs.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(20).ToList() : []);
                    break;
                case "link" when Uri.TryCreate(S("href"), UriKind.Absolute, out var link) && link.Scheme is "https" or "http" or "mailto":
                    _ = WindowHelpers.OpenLinkAsync(link); // in Crew's browser; Ctrl+click the default one
                    break;
                case "position": Position?.Invoke(I("at"), I("count")); break;
                case "reply": Reply?.Invoke(S("thread"), S("text")); break;
                case "edit": Edit?.Invoke(S("thread"), I("note"), S("text")); break;
                case "resolve": Resolve?.Invoke(S("thread")); break;
                case "mention": Mention?.Invoke(S("thread"), S("partial"), I("req")); break;
                case "discuss": Discuss?.Invoke(S("thread"), S("text")); break;
                case "comment": Comment?.Invoke(S("key"), B("left"), I("start"), I("line"), S("text")); break;
                case "hunk" when m.TryGetProperty("hunk", out var h) && h.ValueKind == JsonValueKind.Array && h.GetArrayLength() == 4:
                    HunkMarked?.Invoke(S("path"), new Hunk(h[0].GetInt32(), h[1].GetInt32(), h[2].GetInt32(), h[3].GetInt32()), B("drop"));
                    break;
                case "dropHunks": DropHunks?.Invoke(); break;
                case "define":
                {
                    var (name, from, imports, before) = (S("name"), S("from"), S("imports"), S("before"));
                    var (text, at, column) = (S("text"), I("line"), I("column")); // a Rust file's: read whole (CodeLookup.RustAsync)
                    Answer(I("req"), "definition", name, B("left"), p => CodeLookup.IsRust(from) ? RustDefinitionAsync(p, from, text, at, column)
                        : DefinitionAsync(p, name, from, imports, before));
                    break;
                }
                case "usages":
                {
                    var (name, from, owner) = (S("name"), S("from"), S("owner"));
                    var (text, at, column) = (S("text"), I("line"), I("column"));
                    Answer(I("req"), "usages", name, B("left"), async p => await FilesOfAsync(p, CodeLookup.IsRust(from)
                        ? await Lookup.RustUsagesAsync(p.Repo, p.Commit, from, text, at, column, CancellationToken.None)
                        : await Lookup.UsagesAsync(p.Repo, p.Commit, name, from, owner, CancellationToken.None)));
                    break;
                }
                case "fixes": AnswerFixes(I("req"), S("line"), I("caret"), S("name"), B("left"), S("from"), S("text")); break;
                case "learn": _ = Spelling.AddAsync(S("word")); break;
                case "assist" when TextAssist.Find(S("action")) is { } action && _web is { } view:
                    var req = I("req");
                    _ = TextAssistUi.RunAsync(view, new Windows.Foundation.Point(I("x"), I("y")), action, S("text"), S("language"),
                        text => { Post(Json(new { type = "assistPut", req, text })); return true; }); // the page says when it couldn't
                    break;
                case "toast" when _web is { } on: WindowHelpers.Toast(on, S("text"), B("error")); break;
                case "openFile": OpenFile?.Invoke(S("path"), I("line")); break;
                case "key" when S("key") is "zoomIn" or "zoomOut": DiffText.By(S("key") == "zoomIn" ? +1 : -1); break;
                case AskKey.Message: AskKey.Press(); break;
                case AskKey.FindMessage: AskKey.PressFind(); break;
                case "key" when S("key") == "switcher": SwitcherKey?.Invoke(); break; // Ctrl+P: the window's palette
                case "key": Key?.Invoke(S("key")); break;
                case "runWith": RunWith?.Invoke(I("x"), I("y")); break;
                case "docSel" when _selAsks.Remove(I("req"), out var ask):
                    ask.TrySetResult(B("found") ? new DocSelection(S("text"), I("start"), I("end"), I("cursor")) : null);
                    break;
                case "scrollTiming": LogScroll(m); break;
                case "docTiming": Log.Write("timing: editor " + S("text")); break;
            }
        }
        catch (Exception ex) { Log.Write("diff view: message: " + ex.Message); }
    }

    // ---- Scroll timing: WinUI's half of the page's (see "Scroll timing" at the end of DiffView/src/main.js) ----------

    private const double WheelQuietMs = 400; // as the page: a burst ends after this long without a wheel event
    private static readonly Stopwatch WheelClock = Stopwatch.StartNew();
    private List<double> _wheelGaps = [], _lastBurstGaps = [];
    private int _wheels, _lastBurstWheels;
    private double _wheelAt = double.NegativeInfinity;

    /// <summary>A wheel event as WinUI's UI thread takes it, before it goes on to the browser: the gap since the one before.</summary>
    private void WheelSeen(object sender, PointerRoutedEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control)) return; // Ctrl + wheel sizes the code
        var now = WheelClock.Elapsed.TotalMilliseconds;
        if (now - _wheelAt > WheelQuietMs)
        {
            (_lastBurstGaps, _wheelGaps) = (_wheelGaps, _lastBurstGaps); // a new burst: the one before is kept for its line
            _wheelGaps.Clear();
            (_lastBurstWheels, _wheels) = (_wheels, 0);
        }
        else _wheelGaps.Add(now - _wheelAt);
        _wheels++;
        _wheelAt = now;
    }

    /// <summary>
    /// The page measured a scroll burst: its numbers and WinUI's for the same burst, as one line in crew.log. Wheel events
    /// even in WinUI but bunched or late in the page point at the forwarding; slow frames at the drawing; neither at the
    /// compositor.
    /// </summary>
    private void LogScroll(JsonElement m)
    {
        // The page sends its burst 400 ms after its last wheel event: a burst under way here is a newer one.
        var (gaps, wheels) = WheelClock.Elapsed.TotalMilliseconds - _wheelAt > WheelQuietMs ? (_wheelGaps, _wheels) : (_lastBurstGaps, _lastBurstWheels);
        double N(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        string Three(string name) => m.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? string.Join("/", a.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Number ? v.GetDouble().ToString("0.0", CultureInfo.InvariantCulture) : "?"))
            : "?";
        if (m.TryGetProperty("kind", out var k) && k.GetString() == "drag")
        {
            Log.Write(string.Create(CultureInfo.InvariantCulture,
                $"timing: diff drag — scroll steps {N("wheels"):0} in {N("ms"):0} ms, gaps p50/p95/max {Three("gaps")} ms; step after the pointer moved {Three("delay")} ms; frames p50/p95/max {Three("frames")} ms, {N("slowFrames"):0} of {N("frameCount"):0} over 33 ms; long tasks {N("longTasks"):0.0} ms"));
            return;
        }
        Log.Write(string.Create(CultureInfo.InvariantCulture,
            $"timing: diff scroll — winui wheel gaps p50/p95/max {Spread(gaps)} ms (n {wheels}); page wheel gaps {Three("gaps")} ms (n {N("wheels"):0}, {N("ms"):0} ms); page input delay {Three("delay")} ms; frames p50/p95/max {Three("frames")} ms, {N("slowFrames"):0} of {N("frameCount"):0} over 33 ms; long tasks {N("longTasks"):0.0} ms"));
    }

    /// <summary>"p50/p95/max" of a list of ms, counted as the page counts them (spread in main.js).</summary>
    private static string Spread(List<double> ms)
    {
        if (ms.Count == 0) return "0.0/0.0/0.0";
        var s = ms.Order().ToArray();
        double Q(double p) => s[Math.Min(s.Length - 1, (int)Math.Floor(p * s.Length))];
        return string.Create(CultureInfo.InvariantCulture, $"{Q(0.5):0.0}/{Q(0.95):0.0}/{s[^1]:0.0}");
    }

    /// <summary>
    /// Crew's theme for the page: its surfaces, text and status colours, and the code colours (PyCharm's dark ones,
    /// see <see cref="Syntax"/>; IntelliJ Light's on a light theme, where the dark ones are too pale to read).
    /// </summary>
    private string ThemeMessage()
    {
        var p = Theme.Current;
        object syntax = p.Dark
            ? new
            {
                plain = Syntax.Plain, keyword = Syntax.Keyword, str = Syntax.Str, number = Syntax.Number, comment = Syntax.Comment,
                function = Syntax.Function, builtin = Syntax.Builtin, self = Syntax.Self, decorator = Syntax.Decorator,
                constant = Syntax.Constant, tag = Syntax.Tag, kwarg = Syntax.Kwarg, doc = Syntax.Doc, dunder = Syntax.Dunder,
            }
            : new
            {
                plain = Syntax.Light.Plain, keyword = Syntax.Light.Keyword, str = Syntax.Light.Str, number = Syntax.Light.Number, comment = Syntax.Light.Comment,
                function = Syntax.Light.Function, builtin = Syntax.Light.Builtin, self = Syntax.Light.Self, decorator = Syntax.Light.Decorator,
                constant = Syntax.Light.Constant, tag = Syntax.Light.Tag, kwarg = Syntax.Light.Kwarg, doc = Syntax.Light.Doc, dunder = Syntax.Light.Dunder,
            };
        return Json(new
        {
            type = "theme",
            theme = new
            {
                css = Crew.Core.Widgets.WidgetContext.CssVariables(WidgetHost.CurrentTheme()), // a viewer's --crew-* colours
                dark = p.Dark, page = p.Page, card = Ground ?? p.Card, card2 = p.Card2, border = p.Border,
                text1 = p.Text1, text2 = p.Text2, text3 = p.Text3,
                accent = p.Accent, accentHover = p.AccentHover, accentPressed = p.AccentPressed, accentText = p.AccentText, onAccent = p.OnAccent,
                success = p.Success, warning = p.Warning, critical = p.Critical, info = p.Info,
                syntax,
            },
        });
    }
}
