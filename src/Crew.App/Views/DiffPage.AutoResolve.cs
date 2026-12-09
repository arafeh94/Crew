using Crew.App.Services;
using Crew.Core.Ai;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Auto resolve, at the top of a pull request's conflicts menu: Conflict AI's model (Settings → Models; else the first in
/// Settings → Relay that runs Claude Code, OpenCode, Codex or Antigravity) opens in a terminal in the bottom panel and resolves the conflicts on
/// crew/resolve-&lt;n&gt;, asking on the pull request about what needs the author (see <see cref="AutoResolve"/>). The
/// first time, a step says what it does, until "Don't show this again". While the branch exists it's Resume.
/// </summary>
public sealed partial class DiffPage
{
    private static readonly ProcessGitRunner GitRunner = new();

    private AutoResolveJob? AutoJob() => _pr is { } pr
        ? new AutoResolveJob(pr.Repo, pr.Pr.Number, pr.Pr.Title, pr.Pr.Head, pr.Pr.Base, _conflicts.Select(c => c.Path).ToList())
        : null;

    private static async Task<bool> HasBranchAsync(string repo, string branch)
    {
        try
        {
            await GitRunner.RunAsync(repo, ["rev-parse", "--verify", "--quiet", "refs/heads/" + branch], CancellationToken.None);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>The menu's first item: Auto resolve with the model it runs, or Resume with the answers waiting.</summary>
    private MenuFlyoutItem AutoResolveItem(FrameworkElement at, AutoResolveJob job, bool resume, RelayAgentCli? cli)
    {
        IconElement icon = resume ? new FontIcon { Glyph = "\uE768" } : ClaudeIcon();
        icon.Foreground = Theme.B(Theme.Current.AccentText);
        var waiting = AutoResolve.Waiting(AllThreads());
        var item = new MenuFlyoutItem
        {
            Text = resume ? "Resume auto resolve" : "Auto resolve",
            Icon = icon,
            KeyboardAcceleratorTextOverride = resume
                ? waiting > 0 ? $"{waiting} answer{(waiting == 1 ? "" : "s")} waiting" : job.Branch
                : cli?.Short ?? "",
        };
        item.Click += (_, _) =>
        {
            if (cli is null)
            {
                Toast(at, "Auto resolve runs Conflict AI in a terminal: pick a Claude Code, OpenCode, Codex or Antigravity model for it in Settings → Models",
                    error: true, action: ("Settings", () => App.ShowSettings("conflict")));
                return;
            }
            if (resume || _host.Settings.AutoResolveIntroHidden) StartAutoResolve(at, job, cli, resume);
            else ShowAutoResolveIntro(at, job, cli);
        };
        return item;
    }

    /// <summary>Opens the model in a terminal in the bottom panel: in the repo for a new run, in the branch's folder to resume.</summary>
    private void StartAutoResolve(FrameworkElement at, AutoResolveJob job, RelayAgentCli cli, bool resume)
    {
        var folder = resume && Directory.Exists(job.Folder) ? job.Folder : job.Repo;
        var prompt = resume ? AutoResolve.ResumePrompt(job) : AutoResolve.StartPrompt(job);
        var title = AutoResolve.Title(job.Number);
        var id = Terminals.NewId();
        MainWindow.OpenDocked(id);
        if (ClaudeLauncher.StartCli(cli.Cli, cli.Env, cli.InteractiveArgs(title, prompt), folder, title, id) is { } why)
            Toast(at, why, error: true);
        else Log.Write($"diff {_key}: auto resolve #{job.Number} {(resume ? "resumed" : "started")} with {cli.Label} in {folder}");
    }

    /// <summary>The first time: what Auto resolve does, step by step, with "Don't show this again"; Start opens the terminal.</summary>
    private void ShowAutoResolveIntro(FrameworkElement at, AutoResolveJob job, RelayAgentCli cli)
    {
        var p = Theme.Current;
        var n = job.Files.Count;
        var repoName = System.IO.Path.GetFileName(job.Repo.TrimEnd('\\', '/'));
        var title = new TextBlock { Text = $"Auto resolve {n} conflict{(n == 1 ? "" : "s")}?", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap };
        var where = new TextBlock { Text = $"{repoName}  ·  {job.Head} ← {job.Base}", FontSize = 13, Foreground = Theme.B(p.Text2), TextWrapping = TextWrapping.Wrap };
        string[] lines =
        [
            $"Makes {job.Branch} from {job.Head} in its own folder and merges {job.Base} into it. Your checkout isn't touched.",
            "Resolves the conflicts that don't need you.",
            "Asks you in a pull request comment about the ones that need you. Answer there, then pick Resume here.",
            $"When none are left, commits the merge, merges {job.Branch} into {job.Head} and pushes it to origin.",
        ];
        var steps = new StackPanel { Spacing = 8 };
        for (var i = 0; i < lines.Length; i++)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var text = new TextBlock { Text = lines[i], FontSize = 13, LineHeight = 19, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text1) };
            Grid.SetColumn(text, 1);
            row.Children.Add(new TextBlock { Text = (i + 1).ToString(), FontSize = 13, LineHeight = 19, Foreground = Theme.B(p.Text3) });
            row.Children.Add(text);
            steps.Children.Add(row);
        }
        var model = new TextBlock { Text = $"Runs in a terminal with {cli.Short}, the model that reviews.", FontSize = 12, Foreground = Theme.B(p.Text2), TextWrapping = TextWrapping.Wrap };
        var never = new CheckBox { Content = "Don't show this again" };
        var cancel = CrewButton("", "Cancel", text: true);
        var start = CrewButton(ClaudeIcon(), "Start", primary: true);
        start.HorizontalAlignment = HorizontalAlignment.Right;
        var buttons = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { cancel, start },
        };
        Grid.SetColumn(start, 1);
        var flyout = new Flyout
        {
            Content = new StackPanel { Spacing = 12, Width = 452, Children = { title, where, steps, model, never, buttons } },
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                BasedOn = FlyoutBase(),
                Setters = { new Setter(FrameworkElement.MaxWidthProperty, 500), new Setter(Control.PaddingProperty, new Thickness(18, 16, 18, 16)) },
            },
        };
        cancel.Click += (_, _) => flyout.Hide();
        start.Click += (_, _) =>
        {
            if (never.IsChecked == true) _host.HideAutoResolveIntro();
            flyout.Hide();
            StartAutoResolve(at, job, cli, resume: false);
        };
        flyout.Opened += (_, _) => start.Focus(FocusState.Programmatic);
        flyout.ShowAt(at);
    }
}
