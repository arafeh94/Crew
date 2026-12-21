using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Projects;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Git tab's Project settings: a repo's own tab among its open files (Files' ⋯ → Project settings, or a
/// right-click on the repository at the top), and what those settings change here: ▶, Run tests and Open in terminal
/// in the project's environment, the formatter picked first, Format on save, the folders Files, search and the folder
/// watcher leave out.
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>A repo's Project settings (kept with its run configurations, in Crew's local state).</summary>
    private Crew.Core.Projects.ProjectSettings ProjectOf(string repo) => Runs.For(repo).Project;

    private static string? ReadIfThere(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>The project's environment for a terminal of it (Open in terminal, ▶, Run tests): its variables, its venv active.</summary>
    private Dictionary<string, string> ProjectEnv(string repo) =>
        ProjectRuns.TerminalEnv(repo, ProjectOf(repo), Exists, ReadIfThere, name => Runs.ProjectSecret(repo, name), Environment.GetEnvironmentVariable("PATH"));

    /// <summary>A file's formatter, the project's pick first (Project settings → Format). Off the UI thread: <paramref name="prefer"/> is read before.</summary>
    private static Formatter? FormatterFor(string repo, string path, string prefer) =>
        CodeFormat.For(repo, path, File.Exists, CodeFormat.OnPath, ReadIfThere, prefer.Length > 0 ? prefer : null);

    /// <summary>Ctrl+S formats the file first: Project settings → Format on save, for a file with a formatter.</summary>
    private bool FormatsOnSave(FileTab t) => t.Formatter is not null && ProjectOf(t.Repo).FormatOnSave;

    /// <summary>
    /// The repo's Project settings tab, made or picked (one per repo): Files shows, the tab opens among the open files.
    /// <paramref name="section"/> scrolls to one of its sections (Run, Files …).
    /// </summary>
    private async Task OpenProjectTabAsync(string repo, string? section = null)
    {
        if (repo.Length == 0) return;
        if (repo != _repo) await OpenRepoLoggedAsync(repo);
        if (repo != _repo) return;
        if (!FilesShown)
        {
            _tabs.Select(FilesTab);
            ShowLeft();
        }
        var t = _tabsHere.Tabs.FirstOrDefault(o => o.Project is not null);
        if (t is null)
        {
            var view = new ProjectSettingsView(repo, Runs, new ProjectSettingsView.Host
            {
                Hidden = () => HiddenOf(repo),
                SetHidden = folders => SetHiddenOf(repo, folders),
                Saved = () => ProjectSaved(repo),
            });
            t = new FileTab { Repo = repo, Path = "", Project = view };
            var tab = t;
            view.DirtyChanged += () =>
            {
                tab.Dirty = view.Dirty;
                PaintTab(tab);
                if (tab == _activeTab) ShowFoot();
            };
            AddTab(t);
        }
        await ShowTabAsync(t, null);
        if (section is not null) t.Project!.Show(section);
    }

    /// <summary>Saved: the open files of the repo learn the formatter picked first and Format on save.</summary>
    private void ProjectSaved(string repo)
    {
        foreach (var o in OpenTabs(o => o.IsFile && o.Repo == repo)) _ = ReadToolsAsync(o);
    }

    /// <summary>
    /// Run tests (Files' ⋯): the project's test command (Project settings → Run, else the guess: pytest, the test
    /// script, dotnet test …) in a new terminal in the bottom panel, in the project's environment and working folder.
    /// </summary>
    private void RunTests(string repo)
    {
        if (repo.Length == 0) return;
        var s = ProjectOf(repo);
        var command = s.TestCommand.Trim();
        if (command.Length == 0)
        {
            var info = ProjectDetector.Detect(repo);
            command = ProjectRuns.GuessTest(repo, info, ReadIfThere, ProjectRuns.Manager(repo, s, Exists, ReadIfThere(Path.Combine(repo, "package.json"))));
        }
        if (command.Length == 0)
        {
            Toast(_root, $"No test command for {Name(repo)} yet", error: true, ("Set", () => _ = OpenProjectTabAsync(repo, "Run")));
            return;
        }
        var run = new ProjectCommand { Program = "terminal", Project = ProjectRuns.WorkFolder(repo, s), Title = "Tests · " + Name(repo), Command = command };
        var terminal = Terminals.NewId();
        MainWindow.OpenDocked(terminal);
        if (CommandRunner.Run(run, _host.Settings, terminal, ProjectEnv(repo)) is { } error) Toast(_root, error, error: true);
        else Log.Write($"git files: ran tests in {Name(repo)}");
    }

    /// <summary>The top bar's repository: a right-click offers its Project settings.</summary>
    private void ProjectMenuOn(FrameworkElement repoCell)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(MenuItem(ProjectSettingsView.TabName, ProjectSettingsView.Glyph, () => _ = OpenProjectTabAsync(_repo), enabled: true));
        menu.Opening += (_, _) => { foreach (var i in menu.Items) i.IsEnabled = _repo.Length > 0; };
        repoCell.ContextFlyout = menu;
    }

    // ---- Hidden folders: Files' Hide and Project settings → Files are one list per repo ---------------------------

    /// <summary>The repo's hidden files and folders (from its top, "/").</summary>
    private IReadOnlyCollection<string> HiddenOf(string repo) =>
        repo == _dirRepo ? [.. _hidden] : LeftAt.Find(repo)?.Hidden.ToList() ?? [];

    /// <summary>Project settings saved the repo's hidden folders: Files, search and the watcher follow.</summary>
    private void SetHiddenOf(string repo, IReadOnlyCollection<string> folders)
    {
        var list = folders.Where(f => f.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (repo == _dirRepo)
        {
            if (_hidden.SetEquals(list)) return;
            _hidden.Clear();
            _hidden.UnionWith(list);
            if (_hidden.Count == 0) _showHidden = false;
            _sel.RemoveAll(s => !_showHidden && HiddenByHand(s));
            ShowDir();
        }
        else LeftAt.For(repo).Hidden = list;
        PlaceChanged();
        HiddenChanged(repo);
    }

    /// <summary>The repo's hidden list changed (Hide, Unhide, Project settings): the watcher's and an open Project settings tab's.</summary>
    private void HiddenChanged(string repo)
    {
        SkipHiddenInWatch();
        foreach (var t in OpenTabs(o => o.Project is not null && o.Repo == repo)) t.Project!.HiddenChanged();
    }

    /// <summary>The watched repo's hidden files and folders, with "\" (read by the watcher's thread: replaced, never changed).</summary>
    private volatile string[] _watchSkip = [];

    private void SkipHiddenInWatch() =>
        _watchSkip = _watching is { Length: > 0 } repo ? HiddenOf(repo).Where(h => h.Length > 0).Select(h => h.Replace('/', '\\')).ToArray() : [];

    /// <summary>A change under a hidden file or folder (node_modules, .venv): the watcher lets it go.</summary>
    private bool InHidden(string rel)
    {
        foreach (var h in _watchSkip)
            if (rel.Equals(h, StringComparison.OrdinalIgnoreCase) || (rel.Length > h.Length && rel[h.Length] == '\\' && rel.StartsWith(h, StringComparison.OrdinalIgnoreCase)))
                return true;
        return false;
    }
}
