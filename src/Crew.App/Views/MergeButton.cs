using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Crew's one merge button, wherever a pull request can be merged (issue page, Diff tab, Pull Requests rows):
/// [merge glyph  METHOD | ▾]. The arrow lists GitHub's methods the repo allows, then the project's commands ticked
/// Merge in Settings (MergeMethods); the pick is the button's action and is remembered. A click runs it: GitHub's
/// methods through the merge dialog (MergeDialog), a command straight away (its "{…}" inputs asked first), after
/// which MergeWatch waits for GitHub to show the pull request merged. Under the methods the arrow also offers Open
/// with Claude (the agent set in Settings → Projects, in the pull request's project) and Close (MergeDialog.ShowClose):
/// actions, never the remembered method, so a click on the button itself only ever merges. They stay offered while
/// GitHub won't merge (a draft, conflicts): only the button itself is greyed then.
/// </summary>
public sealed class MergeButton
{
    private readonly Func<IReadOnlyList<string>> _repos;
    private readonly Func<Task<IReadOnlyList<PrDetails>>> _prs;
    private readonly Action<IReadOnlyList<PrDetails>> _merged;
    private readonly Action<IReadOnlyList<PrDetails>> _closed;

    /// <summary>
    /// Work started elsewhere: a project command (Claude Merge) or Open with Claude opened its tab. A panel the button
    /// sits in closes then (the issue page's Merge pull request), as it does after a merge.
    /// </summary>
    private readonly Action _started;
    private readonly Button _main, _arrow;
    private readonly MenuFlyout _menu = new() { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
    private string? _blocker;

    /// <summary>The remembered method changed (a pick on any merge button).</summary>
    private static event Action? Picked;

    public FrameworkElement Root { get; }

    /// <summary>The label part's width, the same on every merge button (the PR table's column fits it and the ⌄).</summary>
    private const double MainWidth = 150;

    /// <param name="repos">The project folders of the pull requests it merges, known before they are read: what it
    /// offers (and so its label) comes from these projects only.</param>
    /// <param name="prs">The pull requests it merges (one, or an issue's open ones), read when it's clicked.</param>
    /// <param name="merged">Called with the ones GitHub merged.</param>
    /// <param name="closed">Called with the ones GitHub closed (the menu's Close). Unset: the Pull Requests page reloads.</param>
    public MergeButton(Func<IReadOnlyList<string>> repos, Func<Task<IReadOnlyList<PrDetails>>> prs, Action<IReadOnlyList<PrDetails>> merged,
        Action<IReadOnlyList<PrDetails>>? closed = null, Action? started = null)
    {
        _started = started ?? (() => { });
        _repos = repos;
        _prs = prs;
        _merged = merged;
        _closed = closed ?? (_ => App.RefreshPullRequests());
        _main = CrewButton(MergeDialog.Glyph, "Merge", primary: true);
        // One fixed size everywhere, label only: the label scales to fill it (SplitButton's fitLabel), smaller for a
        // long command title, bigger for a short one, and never changes the button's size.
        _main.Width = MainWidth;
        var (root, arrow) = SplitButton(_main, "Merge method", primary: true, fitLabel: true, arrowWidth: 30);
        _arrow = arrow;
        _arrow.Flyout = _menu;
        root.VerticalAlignment = VerticalAlignment.Center;
        Root = root;
        // Right-click: ask GitHub again which methods the repos allow, and re-read their commands.
        Hint(_main, "Right-click to refresh the merge methods");
        Root.RightTapped += (_, e) => { e.Handled = true; Reload(); };
        _main.Click += async (_, _) => await RunAsync();
        // A pick on one merge button shows on all of them (it's one remembered choice).
        // Taken out and put back at once (a kept row in a list), Unloaded can come after the new Loaded: still listen then.
        Root.Loaded += (_, _) => { Picked -= Refresh; Picked += Refresh; Refresh(); };
        Root.Unloaded += (_, _) => { if (!Root.IsLoaded) Picked -= Refresh; };
        _menu.Opening += async (_, _) => await FillMenuAsync();
    }

    public bool IsEnabled
    {
        set
        {
            _enabled = value;
            _main.IsEnabled = value;
            _arrow.IsEnabled = value && !_conflict;
        }
    }

    private bool _enabled = true, _conflict;

    /// <summary>Takes the full width it's given (the Diff page's footer, under Mark all read) instead of its fixed one.</summary>
    public void Fill()
    {
        _main.Width = double.NaN;
        _main.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (Root is Grid g) g.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        Root.HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    /// <summary>
    /// Why it can't merge now, or null. Blocked, the button is greyed and its label says why in a word or two
    /// ("⚠ CONFLICTS", <see cref="PrDetails.BlockerLabel"/>); a click says it in full.
    /// </summary>
    public string? Blocker
    {
        set
        {
            _blocker = value;
            _main.Opacity = value is null ? 1 : 0.45; // other blockers keep the arrow: Open with Claude and Close still work
            // A conflict locks the arrow too: no method can merge it until the conflict is resolved.
            _conflict = value is not null && PrDetails.BlockerLabel(value) == "Conflicts";
            _arrow.IsEnabled = _enabled && !_conflict;
            _arrow.Opacity = _conflict ? 0.45 : 1;
            ShowLabel();
        }
    }

    /// <summary>The method a click runs (its label while nothing blocks the merge).</summary>
    private string _label = "Merge";

    private static CrewSettings Settings => AppHost.Instance.Settings;

    /// <summary>The project's commands offered on the merge button (its Project settings' Commands ticked Merge).</summary>
    private static IReadOnlyList<ProjectCommand> CommandsOf(string repo) => MergeMethods.For(AppHost.Instance.Runs.For(repo).Project.Commands, repo);

    /// <summary>
    /// Shows the method a click would run for these projects: the remembered one when they offer it, else the first
    /// they offer (another project's command never shows). Call it when the pull request it merges changes.
    /// </summary>
    public void Refresh()
    {
        var repos = _repos();
        IReadOnlySet<string> allowed = new HashSet<string> { "merge", "squash", "rebase" };
        foreach (var repo in repos)
        {
            var asked = MergeDialog.AllowedOf(repo);
            if (asked.IsCompletedSuccessfully) allowed = allowed.Intersect(asked.Result).ToHashSet();
            else if (!asked.IsCompleted && _waitingFor.Add(asked)) // again once GitHub answers: once, however often it's asked meanwhile
                _ = asked.ContinueWith(_ => App.RunOnUi(() => { _waitingFor.Remove(asked); Refresh(); }), TaskScheduler.Default);
        }
        var options = MergeMethods.Options(allowed, repos.SelectMany(CommandsOf).ToList());
        var chosen = MergeMethods.Chosen(Settings.MergeMethod, options);
        SetLabel(options.FirstOrDefault(o => o.Id == chosen)?.Label ?? "Merge");
    }

    private void SetLabel(string label)
    {
        _label = label;
        ShowLabel();
    }

    /// <summary>The answers <see cref="Refresh"/> waits for (one wait each).</summary>
    private readonly HashSet<Task> _waitingFor = [];

    /// <summary>What the label shows now: the same again changes nothing.</summary>
    private (string Label, string? Blocker)? _shown;

    /// <summary>The method's name, or while blocked the reason's icon and name.</summary>
    private void ShowLabel()
    {
        if (_shown == (_label, _blocker) && _labelRow is not null) return;
        if (_main.Content is not Viewbox box) return;
        // The icon and the words side by side, each centred on the row (the icon as a Run sat on the text's baseline,
        // above the capitals). Made once: the icon shows only while blocked.
        if (_labelRow is null)
        {
            if (box.Child is not TextBlock first) return;
            box.Child = null;
            first.VerticalAlignment = VerticalAlignment.Center;
            _blockIcon.FontSize = first.FontSize;
            _labelRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _blockIcon, first } };
            box.Child = _labelRow;
        }
        _shown = (_label, _blocker);
        var text = (TextBlock)_labelRow.Children[1];
        text.Inlines.Clear();
        if (_blocker is { } why)
        {
            var label = PrDetails.BlockerLabel(why);
            _blockIcon.Glyph = BlockerGlyph(label);
            _blockIcon.Visibility = Visibility.Visible;
            text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = label.ToUpperInvariant() });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_main, "Can't merge: " + why);
            return;
        }
        _blockIcon.Visibility = Visibility.Collapsed;
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = _label.ToUpperInvariant() });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_main, _label);
    }

    private StackPanel? _labelRow;
    private readonly FontIcon _blockIcon = new() { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };

    private static string BlockerGlyph(string label) => label switch
    {
        "Conflicts" => "\uE7BA",
        "Draft" => "\uE70F",
        "Needs approval" => "\uE823",
        "Changes requested" => "\uE711",
        "Checking…" => "\uE895",
        "Merged" => "\uE73E",
        _ => "\uE7BA",
    };

    /// <summary>Right-click: forgets what GitHub said the repos allow and asks again; the label follows.</summary>
    private void Reload()
    {
        var repos = _repos();
        foreach (var repo in repos) MergeDialog.ForgetAllowed(repo);
        Refresh();
        Toast(Root, repos.Count == 0 ? "Nothing to refresh: no project picked." : "Refreshing the merge methods…");
    }

    /// <summary>What it offers for these pull requests: GitHub's methods every repo allows, then their projects' commands.</summary>
    private static async Task<IReadOnlyList<MergeMethods.Option>> OptionsAsync(IReadOnlyList<PrDetails> prs)
    {
        var repos = prs.Select(p => p.Repo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        IReadOnlySet<string> allowed = new HashSet<string> { "merge", "squash", "rebase" };
        foreach (var repo in repos)
        {
            try { allowed = allowed.Intersect(await MergeDialog.AllowedOf(repo)).ToHashSet(); }
            catch (Exception ex) { Log.Write($"merge {repo}: allowed methods: {ex.Message}"); } // gh refuses a forbidden one
        }
        var commands = repos.SelectMany(CommandsOf).ToList();
        return MergeMethods.Options(allowed, commands);
    }

    private async Task FillMenuAsync()
    {
        _menu.Items.Clear();
        _menu.Items.Add(new MenuFlyoutItem { Text = "Loading…", IsEnabled = false });
        IReadOnlyList<MergeMethods.Option> options;
        IReadOnlyList<PrDetails> prs = [];
        try { prs = await _prs(); options = await OptionsAsync(prs); }
        catch (Exception ex) { Log.Write("merge button: " + ex.Message); options = MergeMethods.Options(new HashSet<string> { "merge", "squash", "rebase" }, []); }
        var chosen = MergeMethods.Chosen(Settings.MergeMethod, options);
        _menu.Items.Clear();
        var commandsStart = true;
        foreach (var o in options)
        {
            if (o.Command is not null && commandsStart) { commandsStart = false; _menu.Items.Add(new MenuFlyoutSeparator()); }
            var item = ChoiceItem(o.Label, null, o.Id == chosen);
            item.Click += (_, _) =>
            {
                MergeDialog.Remember(s => s.MergeMethod = o.Id);
                SetLabel(o.Label);
                Picked?.Invoke();
            };
            _menu.Items.Add(item);
        }
        SetLabel(options.FirstOrDefault(o => o.Id == chosen)?.Label ?? "Merge");
        if (prs.Count == 0) return;
        _menu.Items.Add(new MenuFlyoutSeparator());
        if (prs.Count == 1 && prs[0].State.Equals("OPEN", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var item in MergeDialog.ReviewItems(prs[0], Root)) _menu.Items.Add(item);
            _menu.Items.Add(new MenuFlyoutSeparator());
        }
        _menu.Items.Add(MenuItem("Open with Claude", () => OpenWithClaude(prs)));
        _menu.Items.Add(MenuItem(prs.Count == 1 ? "Close pull request" : "Close pull requests", () => MergeDialog.ShowClose(_main, prs, _closed)));
    }

    /// <summary>Starts the agent set in Settings → Projects (its runner too) in each pull request's project, on it.</summary>
    private void OpenWithClaude(IReadOnlyList<PrDetails> prs)
    {
        foreach (var pr in prs)
        {
            var repoName = System.IO.Path.GetFileName(pr.Repo.TrimEnd('\\', '/'));
            var error = ClaudeLauncher.Open(Settings.AgentProvider, Settings.AgentRunner, pr.Repo, $"{repoName} #{pr.Pr.Number}",
                Crew.Core.Issues.ClaudeTask.PrSystemPrompt(pr.Pr, PullRequests.IssueKeyOf(pr.Pr)), Crew.Core.Issues.ClaudeTask.PrPrompt(pr.Pr), plan: false);
            if (error is not null) { Toast(_main, error, error: true); return; }
        }
        _started();
    }

    private async Task RunAsync()
    {
        if (_blocker is { } why) { Toast(_main, "Can't merge: " + why); return; }
        IReadOnlyList<PrDetails> prs;
        IReadOnlyList<MergeMethods.Option> options;
        try
        {
            prs = await _prs();
            options = await OptionsAsync(prs);
        }
        catch (Exception ex) { Toast(_main, "Couldn't read the pull request: " + ex.Message, error: true); return; }
        if (prs.Count == 0) return;
        var chosen = options.FirstOrDefault(o => o.Id == MergeMethods.Chosen(Settings.MergeMethod, options));
        if (chosen is null) { Toast(_main, "GitHub allows no merge method here", error: true); return; }
        SetLabel(chosen.Label);
        if (chosen.Command is not { } command) { MergeDialog.Show(_main, prs, chosen.Id, _merged); return; }
        RunCommand(prs.Where(p => CommandsOf(p.Repo).Any(c => MergeMethods.Id(c) == chosen.Id)).ToList(), command, chosen.Label);
    }

    /// <summary>
    /// Runs the command once per pull request of its project, with its inputs asked first when it has some. Each run
    /// opens as a new tab in the bottom panel (titled with its pull request's number), never in the tab area.
    /// </summary>
    private void RunCommand(IReadOnlyList<PrDetails> prs, ProjectCommand command, string label)
    {
        string? Run(IReadOnlyDictionary<string, string> typed)
        {
            foreach (var pr in prs)
            {
                var filled = command.In(pr.Repo, MergeMethods.Fill(command.Command, pr.Pr, typed)); // runs in the pull request's project
                filled.Title = $"{(string.IsNullOrWhiteSpace(command.Title) ? label : command.Title)} #{pr.Pr.Number}";
                var terminal = Terminals.NewId();
                MainWindow.OpenDocked(terminal);
                if (CommandRunner.Run(filled, Settings, terminal) is { } error) return error;
                MergeWatch.Start(pr, label, _merged);
            }
            Toast(_main, $"{label} started for {string.Join(", ", prs.Select(p => "#" + p.Pr.Number))}");
            _started();
            return null;
        }
        var inputs = MergeMethods.Inputs(command.Command);
        if (inputs.Count == 0)
        {
            if (Run(new Dictionary<string, string>()) is { } error) Toast(_main, error, error: true);
            return;
        }
        var flyout = IssuePage.PickerFlyout(Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight);
        CommandPrompt.Show(flyout, label, CommandRunner.Label(command.Program) + " · " + command.Command, inputs, Settings, Run);
        flyout.ShowAt(_main);
    }
}
