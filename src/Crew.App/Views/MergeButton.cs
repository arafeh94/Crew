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
    private readonly Button _main, _arrow;
    private readonly MenuFlyout _menu = new() { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
    private string? _blocker;

    /// <summary>The remembered method changed (a pick on any merge button).</summary>
    private static event Action? Picked;

    public FrameworkElement Root { get; }

    /// <summary>The label part's width, the same on every merge button (the PR table's column fits it and the ⌄).</summary>
    private const double MainWidth = 150;

    /// <summary>The tallest the label grows (a short one like "Merge"), so the button's height stays the same.</summary>
    private const double LabelHeight = 18;

    /// <param name="repos">The project folders of the pull requests it merges, known before they are read: what it
    /// offers (and so its label) comes from these projects only.</param>
    /// <param name="prs">The pull requests it merges (one, or an issue's open ones), read when it's clicked.</param>
    /// <param name="merged">Called with the ones GitHub merged.</param>
    /// <param name="closed">Called with the ones GitHub closed (the menu's Close). Unset: the Pull Requests page reloads.</param>
    public MergeButton(Func<IReadOnlyList<string>> repos, Func<Task<IReadOnlyList<PrDetails>>> prs, Action<IReadOnlyList<PrDetails>> merged,
        Action<IReadOnlyList<PrDetails>>? closed = null)
    {
        _repos = repos;
        _prs = prs;
        _merged = merged;
        _closed = closed ?? (_ => App.RefreshPullRequests());
        _main = CrewButton(MergeDialog.Glyph, "Merge", primary: true);
        _main.CornerRadius = new CornerRadius(4, 0, 0, 4);
        // One fixed size everywhere, label only (no icon): the label scales to fill it, smaller for a long command
        // title, bigger for a short one (up to LabelHeight), and never changes the button's size.
        _main.Width = MainWidth;
        _main.Padding = new Thickness(12, 6, 12, 6);
        _main.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _main.VerticalAlignment = VerticalAlignment.Stretch;
        if (_main.Content is StackPanel look && look.Children.OfType<TextBlock>().FirstOrDefault() is { } text)
        {
            look.Children.Clear();
            _main.Content = new Viewbox
            {
                Child = text,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                StretchDirection = StretchDirection.Both,
                Height = LabelHeight,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        // The ⌄: a narrow square-ish part of the same button, its chevron centred, a hairline between the two.
        _arrow = CrewButton("", "", primary: true);
        _arrow.Content = new FontIcon { Glyph = "", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _arrow.CornerRadius = new CornerRadius(0, 4, 4, 0);
        _arrow.Padding = new Thickness(0);
        _arrow.Width = 30;
        _arrow.VerticalAlignment = VerticalAlignment.Stretch;
        _arrow.HorizontalContentAlignment = HorizontalAlignment.Center;
        _arrow.VerticalContentAlignment = VerticalAlignment.Center;
        _arrow.Margin = new Thickness(1, 0, 0, 0);
        _arrow.Flyout = _menu;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_arrow, "Merge method");
        var root = new Grid { VerticalAlignment = VerticalAlignment.Center };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_arrow, 1);
        root.Children.Add(_main);
        root.Children.Add(_arrow);
        Root = root;
        // Right-click: ask GitHub again which methods the repos allow, and re-read their commands.
        ToolTipService.SetToolTip(_main, "Right-click to refresh the merge methods");
        Root.RightTapped += (_, e) => { e.Handled = true; Reload(); };
        _main.Click += async (_, _) => await RunAsync();
        // A pick on one merge button shows on all of them (it's one remembered choice).
        Root.Loaded += (_, _) => { Picked += Refresh; Refresh(); };
        Root.Unloaded += (_, _) => Picked -= Refresh;
        _menu.Opening += async (_, _) => await FillMenuAsync();
    }

    public bool IsEnabled { set => _main.IsEnabled = _arrow.IsEnabled = value; }

    /// <summary>Takes the full width it's given (the Diff page's footer, under Resolve all) instead of its fixed one.</summary>
    public void Fill()
    {
        _main.Width = double.NaN;
        _main.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (Root is Grid g) g.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        Root.HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    /// <summary>Why it can't merge now (greyed; a click says why), or null.</summary>
    public string? Blocker
    {
        set
        {
            _blocker = value;
            _main.Opacity = value is null ? 1 : 0.45; // the arrow stays: Open with Claude and Close still work
        }
    }

    private static CrewSettings Settings => AppHost.Instance.Settings;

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
            else if (!asked.IsCompleted) _ = asked.ContinueWith(_ => App.RunOnUi(Refresh), TaskScheduler.Default); // again once GitHub answers
        }
        var options = MergeMethods.Options(allowed, repos.SelectMany(r => MergeMethods.For(Settings, r)).Distinct().ToList());
        var chosen = MergeMethods.Chosen(Settings.MergeMethod, options);
        SetLabel(options.FirstOrDefault(o => o.Id == chosen)?.Label ?? "Merge");
    }

    private void SetLabel(string label)
    {
        if (_main.Content is Viewbox { Child: TextBlock text }) text.Text = label.ToUpperInvariant();
    }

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
        var commands = repos.SelectMany(r => MergeMethods.For(Settings, r)).Distinct().ToList();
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
            var item = new RadioMenuFlyoutItem { Text = o.Label, GroupName = "merge-method", IsChecked = o.Id == chosen };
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
        var claude = new MenuFlyoutItem { Text = "Open with Claude" };
        claude.Click += (_, _) => OpenWithClaude(prs);
        _menu.Items.Add(claude);
        var close = new MenuFlyoutItem { Text = prs.Count == 1 ? "Close pull request" : "Close pull requests" };
        close.Click += (_, _) => MergeDialog.ShowClose(_main, prs, _closed);
        _menu.Items.Add(close);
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
        RunCommand(prs.Where(p => MergeMethods.For(Settings, p.Repo).Contains(command)).ToList(), command, chosen.Label);
    }

    /// <summary>Runs the command once per pull request of its project, with its inputs asked first when it has some.</summary>
    private void RunCommand(IReadOnlyList<PrDetails> prs, ProjectCommand command, string label)
    {
        string? Run(IReadOnlyDictionary<string, string> typed)
        {
            foreach (var pr in prs)
            {
                var filled = command.In(pr.Repo, MergeMethods.Fill(command.Command, pr.Pr, typed)); // runs in the pull request's project
                if (CommandRunner.Run(filled, Settings) is { } error) return error;
                MergeWatch.Start(pr, label, _merged);
            }
            Toast(_main, $"{label} started for {string.Join(", ", prs.Select(p => "#" + p.Pr.Number))}");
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
