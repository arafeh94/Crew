using Crew.App.Services;
using Crew.Core.Browser;
using Crew.Core.Git;
using Microsoft.UI.Xaml;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A project's run in Crew's browser: ▶ opens the app (its dev server's address, or its plain pages served from the
/// folder) in a page of Crew's browser shown as one of the Git tab's file tabs, beside the code. The page is the
/// project's: the agent's browser tool lists it with the project, and Ask Claude in that repo is told about it. A page
/// it opens (a popup, target=_blank) is another tab beside it.
/// </summary>
internal sealed partial class GitPage : IBrowserHost
{
    /// <summary>A page of Crew's browser as a tab among the open files: nothing to save; closing the tab closes the page.</summary>
    private sealed class WebTab(BrowserPage page) : ITabPage
    {
        public BrowserPage Page { get; } = page;
        public bool Dirty => false;
        public event Action? DirtyChanged { add { } remove { } }
        public bool Save() => true;
        public bool SaveOnClose(Action discard) => true;
        public void Shown() => BrowserPages.Use(Page);
        public void Closed() => Page.Close();
    }

    private const string WebGlyph = "\uE774";

    /// <summary>The tab showing the project's app, when it's open.</summary>
    private FileTab? RunTabOf(string repo) => AllTabs(o => o.Web is { Page.Closed: false } w && w.Page.Project == repo && w.Page.Opener is null).FirstOrDefault();

    /// <summary>
    /// The project's app in Crew's browser, in a tab of its files: the run's tab again when it has one (it goes to the
    /// address), else a new one. <paramref name="folder"/> with <paramref name="page"/>: plain pages served from the folder.
    /// </summary>
    public async Task OpenRunPageAsync(string repo, string url, string? folder = null, string? page = null)
    {
        if (repo.Length == 0) return;
        if (repo != _repo) await OpenRepoLoggedAsync(repo);
        if (repo != _repo) return;
        if (!FilesShown)
        {
            _tabs.Select(FilesTab);
            ShowLeft();
        }
        var t = RunTabOf(repo);
        if (t is null)
        {
            var browser = new BrowserPage(folder is null ? url : null, project: repo);
            t = WebTabOf(browser, repo);
            AddTab(t);
            await ShowTabAsync(t, null);
            if (folder is not null) await browser.OpenFolderAsync(folder, page ?? "index.html");
        }
        else
        {
            await ShowTabAsync(t, null);
            if (folder is not null) await t.Web!.Page.OpenFolderAsync(folder, page ?? "index.html");
            else t.Web!.Page.Go(url);
        }
        BrowserPages.Use(t.Web!.Page);
    }

    /// <summary>
    /// A .browser file opened from Files: its link in a page of Crew's browser, as a tab beside the files, with its
    /// headers, cookies and storage (<see cref="BrowserFile"/>). Opened again, the same tab takes the file as it is now.
    /// A file that can't be read (empty, not JSON, no url) opens as text to fix, and a toast says what's wrong.
    /// </summary>
    private async Task LaunchBrowserFileAsync(string rel)
    {
        var full = RepoFileOps.Full(_repo, rel);
        string text;
        try { text = await File.ReadAllTextAsync(full); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Toast(_root, "Couldn't read " + RepoFileOps.NameOf(rel) + ": " + First(ex.Message), error: true);
            return;
        }
        var (file, error) = BrowserFile.Parse(text);
        if (file is null)
        {
            Toast(_root, error!, error: true);
            await OpenTabAsync(rel, edit: true);
            return;
        }
        var t = _tabsHere.Tabs.FirstOrDefault(o => o.Web is { Page.Closed: false } w && string.Equals(w.Page.FromFile, full, StringComparison.OrdinalIgnoreCase));
        if (t is null)
        {
            var browser = new BrowserPage(null, project: _repo) { FromFile = full };
            t = WebTabOf(browser, _repo);
            t.Title = file.Title ?? System.IO.Path.GetFileNameWithoutExtension(rel);
            AddTab(t);
        }
        await ShowTabAsync(t, null);
        BrowserPages.Use(t.Web!.Page);
        await t.Web.Page.LaunchAsync(file);
    }

    /// <summary>A file tab for a page of the browser: its title on the tab, the globe its icon.</summary>
    private FileTab WebTabOf(BrowserPage browser, string repo)
    {
        browser.Host = this;
        var t = new FileTab { Repo = repo, Path = "", Web = new WebTab(browser), Title = "Browser" };
        browser.TitleChanged += title =>
        {
            t.Title = string.IsNullOrWhiteSpace(title) ? "Browser" : title;
            if (t.Name is not null) ShowName(t);
            if (_activeTab == t) ShowFoot();
        };
        return t;
    }

    private FileTab? TabOf(BrowserPage page) => _repoTabs.Values.SelectMany(r => r.Tabs).FirstOrDefault(t => t.Web?.Page == page);

    string IBrowserHost.Place(BrowserPage page) => "Git files · " + Name(TabOf(page)?.Repo ?? page.Project ?? "");

    void IBrowserHost.Show(BrowserPage page)
    {
        if (TabOf(page) is not { } t) return;
        App.ShowGit();
        _ = ShowWebAsync(t);
    }

    private async Task ShowWebAsync(FileTab t)
    {
        if (t.Repo != _repo) await OpenRepoLoggedAsync(t.Repo);
        if (t.Repo != _repo) return;
        if (!FilesShown) _tabs.Select(FilesTab);
        await ShowTabAsync(t, null);
    }

    /// <summary>A page the run's page opened: a tab after it, in front, so its browser starts in the tree at once.</summary>
    void IBrowserHost.Adopt(BrowserPage page, BrowserPage opener)
    {
        var at = TabOf(opener);
        var repo = at?.Repo ?? _repo;
        var t = WebTabOf(page, repo);
        if (repo == _repo || ListOf(repo) == _tabsHere)
        {
            var was = _tabsHere.Active;
            if (at is not null) _tabsHere.Active = at; // after the opener, as a link's tab
            AddTab(t);
            _ = ShowTabAsync(t, null);
            if (was is not null && was != at) PaintTab(was);
        }
        else if (ListOf(repo) is { } list)
        {
            // The opener's repo isn't on screen: the tab waits there; the page starts once it shows.
            BuildTab(t);
            list.Tabs.Insert(at is null ? list.Tabs.Count : list.Tabs.IndexOf(at) + 1, t);
        }
    }

    void IBrowserHost.Close(BrowserPage page)
    {
        if (TabOf(page) is { } t) _ = CloseTabAsync(t, ask: false);
        else page.Close();
    }

    /// <summary>The repo's pages in Crew's browser, for Ask Claude's prompt (the agent reaches them by id).</summary>
    private static IReadOnlyList<BrowserTabInfo>? BrowserOfRepo(string repo) =>
        BrowserPages.Of(repo) is { Count: > 0 } pages ? pages.Select(BrowserPages.Info).ToList() : null;

    /// <summary>
    /// Something seen elsewhere in Crew (a page of its browser) for Ask Claude: the box gets it (after what's typed
    /// there), on <paramref name="repo"/> when given. Why it can't, or null.
    /// </summary>
    public string? AskAbout(string text, string? repo)
    {
        if (repo is not null && repo != _repo)
        {
            _ = AskAboutAsync(text, repo);
            return null;
        }
        if (_repo.Length == 0) return "Pick a project in the Git tab first";
        ViewerAsk(text);
        return null;
    }

    private async Task AskAboutAsync(string text, string repo)
    {
        await OpenRepoLoggedAsync(repo);
        if (repo == _repo) ViewerAsk(text);
        else Toast(_root, "That project couldn't be opened", error: true);
    }

    /// <summary>A web page tab's right-click menu: what it can do (the file items don't apply).</summary>
    private void FillWebTabMenu(Microsoft.UI.Xaml.Controls.MenuFlyout menu, FileTab t)
    {
        var page = t.Web!.Page;
        var tabs = _tabsHere.Tabs;
        var at = tabs.IndexOf(t);
        menu.Items.Add(MenuItem("Reload", "\uE72C", () => page.Core?.Reload()));
        menu.Items.Add(MenuItem("Copy address", "\uE71B", () => CopyText(page.Core?.Source ?? "")));
        menu.Items.Add(MenuItem("DevTools", "\uEC7A", () => page.Core?.OpenDevToolsWindow()));
        menu.Items.Add(new Microsoft.UI.Xaml.Controls.MenuFlyoutSeparator());
        menu.Items.Add(MenuItem("Close", "\uE711", () => _ = CloseTabAsync(t, ask: true), "Ctrl+W"));
        menu.Items.Add(MenuItem("Close others", "\uE711", () => _ = CloseManyAsync(tabs.Where(o => o != t).ToList()), enabled: tabs.Count > 1));
        menu.Items.Add(MenuItem("Close to the right", "\uE711", () => _ = CloseManyAsync(tabs.Skip(at + 1).ToList()), enabled: at < tabs.Count - 1));
    }
}
