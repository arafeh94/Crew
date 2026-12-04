using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// "Merge #n?": the one merge dialog, opened from the Pull Requests list's merge icon and the Diff tab's Merge button.
/// It shows the repo, the branch and where it goes, the commit message and "Delete branch after merge", and one
/// button per merge method the repo allows; the last method used is the primary one.
/// </summary>
public static class MergeDialog
{
    private static readonly PullRequests Prs = new(new ProcessGitRunner("gh"));

    /// <summary>Each repo's allowed merge methods, asked once while Crew runs.</summary>
    private static readonly Dictionary<string, Task<IReadOnlySet<string>>> Allowed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The merge glyph (branches joining), used by every merge button.</summary>
    public const string Glyph = "";

    public static void Show(FrameworkElement anchor, PrDetails pr, Action<PrDetails> merged)
    {
        var p = Theme.Current;
        var n = pr.Pr.Number;
        var repoName = System.IO.Path.GetFileName(pr.Repo.TrimEnd('\\', '/'));
        if (IsMerging(pr)) { Toast(anchor, $"#{n} is merging: a notification will say when it's done"); return; }

        var message = new TextBox
        {
            Text = $"{pr.Pr.Title} (#{n})",
            Header = "Commit message",
            MinHeight = 0,
            Height = double.NaN,
        };
        var delete = new CheckBox { Content = "Delete branch after merge", IsChecked = true };
        // After the merge the task moves to QA in Jira, when its key is in the PR's title or branch and Jira allows
        // the move: read when the dialog opens (a skeleton meanwhile), ticked by default, untick to leave it.
        var issueKey = PullRequests.IssueKeyOf(pr.Pr);
        var toQa = new CheckBox { IsChecked = true, Visibility = Visibility.Collapsed };
        // When the task won't move: why, in a quiet line (it's in QA already, or Jira has no move there).
        var qaNote = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text2), Visibility = Visibility.Collapsed };
        Crew.Core.Jira.Transition? qa = null;
        var qaLoading = Bone(280, 18, 4);
        qaLoading.Visibility = issueKey is null ? Visibility.Collapsed : Visibility.Visible;
        var cancel = CrewButton("", "Cancel", text: true);
        var methods = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var buttons = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { cancel, methods },
        };
        Grid.SetColumn(methods, 1);
        methods.Children.Add(Bone(150, 32, 6)); // until the repo's methods are known

        var content = new StackPanel
        {
            Spacing = 12,
            Width = 420,
            Children =
            {
                new TextBlock { Text = $"Merge #{n}?", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) },
                Where(pr, repoName),
                message,
                delete,
                qaLoading,
                toQa,
                qaNote,
                buttons,
            },
        };
        var flyout = new Flyout
        {
            Content = content,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                BasedOn = FlyoutBase(),
                Setters = { new Setter(FrameworkElement.MaxWidthProperty, 480), new Setter(Control.PaddingProperty, new Thickness(18, 16, 18, 16)) },
            },
        };
        cancel.Click += (_, _) => flyout.Hide();

        // The dialog closes at once and GitHub merges in the background; a Windows notification says how it went
        // (a failed one opens the pull request when clicked).
        async Task Merge(string method, Button clicked)
        {
            var subject = message.Text;
            var deleteBranch = delete.IsChecked == true;
            Remember(s => s.MergeMethod = method);
            flyout.Hide();
            Toast(anchor, $"Merging #{n} in the background: a notification will say when it's done");
            var move = toQa.IsChecked == true && qa is { } next && issueKey is { } k ? (k, next) : ((string, Crew.Core.Jira.Transition)?)null;
            if (await MergeInBackgroundAsync(pr, method, deleteBranch, subject, move)) merged(pr);
        }

        async Task ReadQaAsync()
        {
            if (issueKey is null || qa is not null) return;
            try
            {
                var jira = AppHost.Instance.Jira;
                var (status, moves) = await Task.Run(async () =>
                    ((await jira.GetIssueAsync(issueKey, CancellationToken.None)).Status, await jira.TransitionsAsync(issueKey, CancellationToken.None)));
                qa = Crew.Core.Issues.Workflow.ToQa(status, moves);
                if (qa is not null)
                {
                    toQa.Content = $"Move {issueKey} from {status} to {qa.ToStatus}";
                    toQa.Visibility = Visibility.Visible;
                }
                else
                {
                    qaNote.Text = Crew.Core.Issues.Workflow.InQaOrLater(status)
                        ? $"{issueKey} is in {status} already: it stays there"
                        : $"{issueKey} stays in {status}: Jira has no move to QA from there";
                    qaNote.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                Log.Write($"merge {repoName}#{n}: {issueKey} moves: {ex.Message}"); // merging still works
                qaNote.Text = $"Couldn't read {issueKey} from Jira: it won't be moved";
                qaNote.Visibility = Visibility.Visible;
            }
            finally { qaLoading.Visibility = Visibility.Collapsed; }
        }

        flyout.Opened += async (_, _) =>
        {
            _ = ReadQaAsync();
            IReadOnlySet<string> allowed;
            try { allowed = await AllowedOf(pr.Repo); }
            catch (Exception ex)
            {
                Log.Write($"merge {repoName}#{n}: allowed methods: {ex.Message}");
                allowed = new HashSet<string> { "merge", "squash", "rebase" }; // gh will refuse a method the repo forbids
            }
            var offered = PullRequests.DialogMethods(allowed);
            var primary = PullRequests.DefaultMethod(AppHost.Instance.Settings.MergeMethod, offered);
            methods.Children.Clear();
            Button? first = null;
            foreach (var id in offered)
            {
                var label = PullRequests.Methods.First(m => m.Id == id).Label;
                var b = CrewButton(id == primary ? Glyph : "", label, primary: id == primary);
                b.Click += async (_, _) => await Merge(id, b);
                methods.Children.Add(b);
                if (id == primary) first = b;
            }
            first?.Focus(FocusState.Programmatic);
        };
        IssueDialog.CloseWhenHidden(flyout, anchor); // another tab shown: the page is hidden, not unloaded
        flyout.ShowAt(anchor);
    }

    /// <summary>repo chip · ⎇ head (trimmed) · → target pill.</summary>
    private static StackPanel Where(PrDetails pr, string repoName)
    {
        var p = Theme.Current;
        var head = new TextBlock
        {
            Text = "⎇ " + pr.Pr.Head,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            Foreground = Theme.B(p.Text2),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 190,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { RepoChip(repoName), head, BranchPill(pr.Pr.Base) },
        };
    }

    /// <summary>The repo's name on its project colour's tint.</summary>
    public static Border RepoChip(string repoName)
    {
        var hex = Theme.Project(repoName);
        return Pill(repoName, Theme.Soft(hex), Theme.B(Theme.ProjectText(hex)), caps: false);
    }

    /// <summary>"→ dev": red with ⚠ for main/master, amber for staging/uat, neutral otherwise.</summary>
    public static Border BranchPill(string baseBranch, string? text = null)
    {
        var p = Theme.Current;
        var s = AppHost.Instance.Settings;
        var kind = PullRequestBoard.Kind(baseBranch, s.CriticalBranches, s.WarningBranches);
        var label = text ?? "→ " + baseBranch + (kind == BranchKind.Critical ? " ⚠" : "");
        var pill = kind switch
        {
            BranchKind.Critical => Pill(label, Theme.Soft(p.Critical), Theme.B(Theme.TextOn(p.Critical)), caps: false),
            BranchKind.Warning => Pill(label, Theme.Soft(p.Warning), Theme.B(Theme.TextOn(p.Warning)), caps: false),
            _ => Pill(label, Theme.B(p.Card2), Theme.B(p.Text2), caps: false),
        };
        ((TextBlock)pill.Child).FontFamily = new FontFamily("Cascadia Mono, Consolas");
        return pill;
    }

    /// <summary>Crew's pill: soft tint, corner 4, 11 px SemiBold.</summary>
    public static Border Pill(string text, Brush back, Brush fore, bool caps = true) => new()
    {
        Background = back,
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(7, 1, 7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Left,
        Child = new TextBlock
        {
            Text = caps ? text.ToUpperInvariant() : text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 40,
            Foreground = fore,
            TextTrimming = TextTrimming.CharacterEllipsis,
        },
    };

    /// <summary>A reviewer's state: Pending amber, Changes requested red, Approved green, Commented neutral.</summary>
    public static Border ReviewPill(PrReviewState state)
    {
        var p = Theme.Current;
        return state switch
        {
            PrReviewState.Pending => Pill("Pending", Theme.Soft(p.Warning), Theme.B(Theme.TextOn(p.Warning))),
            PrReviewState.ChangesRequested => Pill("Changes requested", Theme.Soft(p.Critical), Theme.B(Theme.TextOn(p.Critical))),
            PrReviewState.Approved => Pill("Approved", Theme.Soft(p.Success), Theme.B(Theme.TextOn(p.Success))),
            _ => Pill("Commented", Theme.B(p.Card2), Theme.B(p.Text2)),
        };
    }

    /// <summary>
    /// git-merge, 16×16: three rings, the left two joined by a bar and the top one curving into the right one.
    /// Nonzero fill: the rings' holes run the other way round.
    /// </summary>
    private const string MergePath =
        "F1 M2,3.25 A2.25,2.25 0 1 1 6.5,3.25 A2.25,2.25 0 1 1 2,3.25 Z M3.5,3.25 A0.75,0.75 0 1 0 5,3.25 A0.75,0.75 0 1 0 3.5,3.25 Z " +
        "M2,12.75 A2.25,2.25 0 1 1 6.5,12.75 A2.25,2.25 0 1 1 2,12.75 Z M3.5,12.75 A0.75,0.75 0 1 0 5,12.75 A0.75,0.75 0 1 0 3.5,12.75 Z " +
        "M9.5,8.25 A2.25,2.25 0 1 1 14,8.25 A2.25,2.25 0 1 1 9.5,8.25 Z M11,8.25 A0.75,0.75 0 1 0 12.5,8.25 A0.75,0.75 0 1 0 11,8.25 Z " +
        "M3.5,5.3 H5 V10.7 H3.5 Z " +
        "M4.6,5.3 C5.6,6.8 7.2,7.5 9.25,7.5 H9.7 V9 H9.25 C7,9 5.6,8.4 4.6,7.4 Z";

    /// <summary>The git-merge shape, for icons (a new geometry each time: an element can't share one).</summary>
    public static Geometry MergeGeometry() =>
        (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), MergePath);

    /// <summary>The git-merge icon (16×16) of the merge icon buttons and the Pull Requests tab.</summary>
    public static IconElement Icon() => new PathIcon { Data = MergeGeometry(), Width = 16, Height = 16 };

    private static Task<IReadOnlySet<string>> AllowedOf(string repo)
    {
        if (!Allowed.TryGetValue(repo, out var t) || t.IsFaulted)
            Allowed[repo] = t = Task.Run(() => Prs.AllowedAsync(repo, CancellationToken.None));
        return t;
    }

    private static readonly HashSet<string> Merging = new(StringComparer.OrdinalIgnoreCase);

    private static string MergeKey(PrDetails pr) => $"{pr.Repo}#{pr.Pr.Number}";

    /// <summary>A merge of this pull request is running in the background.</summary>
    public static bool IsMerging(PrDetails pr)
    {
        lock (Merging) return Merging.Contains(MergeKey(pr));
    }

    /// <summary>Merges with gh off the UI thread, then notifies. True when GitHub merged it. Never throws.</summary>
    /// <param name="toQa">The task and its move to QA, made once GitHub has merged.</param>
    private static async Task<bool> MergeInBackgroundAsync(PrDetails pr, string method, bool deleteBranch, string subject,
        (string Key, Crew.Core.Jira.Transition Move)? toQa)
    {
        var n = pr.Pr.Number;
        var repoName = System.IO.Path.GetFileName(pr.Repo.TrimEnd('/', System.IO.Path.DirectorySeparatorChar));
        var key = MergeKey(pr);
        lock (Merging) if (!Merging.Add(key)) return false;
        try
        {
            await Task.Run(() => Prs.MergeAsync(pr.Repo, n, method, deleteBranch, subject, CancellationToken.None));
        }
        catch (Exception ex)
        {
            Log.Write($"merge {repoName}#{n}: {ex.Message}");
            Toasts.ShowMergeFailed($"Couldn't merge #{n}", $"{repoName}: {FirstLine(ex.Message)}", pr);
            return false;
        }
        finally { lock (Merging) Merging.Remove(key); }
        var body = $"{repoName} · {pr.Pr.Title}";
        if (toQa is { } qa)
        {
            try
            {
                var moved = await AppHost.Instance.TransitionAsync(qa.Key, qa.Move.ToStatus, CancellationToken.None, [qa.Move]);
                body += $"\n{qa.Key} moved to {moved.ToStatus}";
            }
            catch (Exception ex)
            {
                Log.Write($"merge {repoName}#{n}: move {qa.Key} to QA: {ex.Message}");
                body += $"\nCouldn't move {qa.Key} to {qa.Move.ToStatus}: {FirstLine(ex.Message)}";
            }
        }
        Toasts.ShowText(method switch
        {
            "squash" => $"#{n} squashed and merged into {pr.Pr.Base}",
            "rebase" => $"#{n} rebased and merged into {pr.Pr.Base}",
            _ => $"#{n} merged into {pr.Pr.Base}",
        }, body);
        _ = Task.Run(async () =>
        {
            try { await AppHost.Instance.Git.FetchNowAsync(pr.Repo, CancellationToken.None); }
            catch (Exception ex) { Log.Write($"merge {repoName}#{n}: fetch after merge: {ex.Message}"); }
        });
        return true;
    }

    private static string FirstLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? s;

    /// <summary>Changes a setting in memory and on disk (the Pull Requests page's choices, the merge method).</summary>
    internal static void Remember(Action<CrewSettings> change)
    {
        var host = AppHost.Instance;
        change(host.Settings);
        var onDisk = host.SettingsStore.Load();
        change(onDisk);
        host.SettingsStore.Save(onDisk);
    }
}
