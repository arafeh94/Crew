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
/// "Squash and merge #n?": the confirm step of the shared merge button (<see cref="MergeButton"/>) for GitHub's methods.
/// It shows each pull request's repo, branch and target, the commit message (one pull request only), "Delete branch
/// after merge" and the task's move to QA, then Cancel and one button for the method picked on the merge button. For
/// one pull request, Request changes turns it into a box for what needs to change, sent as a GitHub review.
/// </summary>
public static class MergeDialog
{
    private static readonly PullRequests Prs = new(new ProcessGitRunner("gh"));

    /// <summary>Each repo's allowed merge methods, asked once while Crew runs.</summary>
    private static readonly Dictionary<string, Task<IReadOnlySet<string>>> Allowed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The merge glyph (branches joining), used by every merge button.</summary>
    public const string Glyph = "";

    public static void Show(FrameworkElement anchor, IReadOnlyList<PrDetails> prs, string method, Action<IReadOnlyList<PrDetails>> merged)
    {
        var p = Theme.Current;
        if (prs.Count == 0) return;
        var pr = prs[0];
        var n = pr.Pr.Number;
        var numbers = string.Join(", ", prs.Select(x => "#" + x.Pr.Number));
        var label = PullRequests.Methods.FirstOrDefault(m => m.Id == method).Label ?? "Merge";
        var repoName = System.IO.Path.GetFileName(pr.Repo.TrimEnd('/', System.IO.Path.DirectorySeparatorChar));
        if (prs.FirstOrDefault(IsMerging) is { } busy) { Toast(anchor, $"#{busy.Pr.Number} is merging: a notification will say when it's done"); return; }

        var message = new TextBox
        {
            Text = $"{pr.Pr.Title} (#{n})",
            Header = "Commit message",
            MinHeight = 0,
            Height = double.NaN,
            Visibility = prs.Count == 1 ? Visibility.Visible : Visibility.Collapsed, // several: each keeps GitHub's own
        };
        var delete = new CheckBox { Content = "Delete branch after merge", IsChecked = true };
        // After the merge the task moves to QA in Jira, when its key is in the PR's title or branch and Jira allows
        // the move: read when the dialog opens (a skeleton meanwhile), ticked by default, untick to leave it.
        var issueKey = prs.Select(x => PullRequests.IssueKeyOf(x.Pr)).FirstOrDefault(k => k is not null);
        var toQa = new CheckBox { IsChecked = true, Visibility = Visibility.Collapsed };
        // When the task won't move: why, in a quiet line (it's in QA already, or Jira has no move there).
        var qaNote = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text2), Visibility = Visibility.Collapsed };
        Crew.Core.Jira.Transition? qa = null;
        var qaLoading = Bone(280, 18, 4);
        qaLoading.Visibility = issueKey is null ? Visibility.Collapsed : Visibility.Visible;
        var cancel = CrewButton("", "Cancel", text: true);
        var confirm = CrewButton(Glyph, label, primary: true);
        // Request changes (one pull request): the dialog becomes a box for what needs to change, sent as a GitHub
        // review; Back returns to the merge. The same dialog with its parts swapped, nothing rebuilt.
        var request = CrewButton("", "Request changes");
        var send = CrewButton("", "Request changes", primary: true);
        var back = CrewButton("", "Back", text: true);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (prs.Count == 1) actions.Children.Add(request);
        actions.Children.Add(confirm);
        var buttons = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { cancel, actions },
        };
        Grid.SetColumn(actions, 1);
        var feedback = new TextBox
        {
            Header = "What needs to change",
            PlaceholderText = "GitHub shows this to the author with the review",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 110,
            MaxHeight = 260,
            Visibility = Visibility.Collapsed,
        };
        var where = new StackPanel { Spacing = 6 };
        foreach (var x in prs) where.Children.Add(Where(x, System.IO.Path.GetFileName(x.Repo.TrimEnd('\\', '/'))));

        var title = new TextBlock { Text = $"{label} {numbers}?", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap };
        var mergeParts = new StackPanel { Spacing = 12, Children = { message, delete, qaLoading, toQa, qaNote } };
        var content = new StackPanel
        {
            Spacing = 12,
            // Wide enough for Cancel, Request changes and the method's button (Squash and merge) side by side: at 420
            // the row overflowed and cut Request changes off on the left.
            Width = 470,
            Children = { title, where, mergeParts, feedback, buttons },
        };
        var flyout = new Flyout
        {
            Content = content,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                BasedOn = FlyoutBase(),
                Setters = { new Setter(FrameworkElement.MaxWidthProperty, 510), new Setter(Control.PaddingProperty, new Thickness(18, 16, 18, 16)) },
            },
        };
        cancel.Click += (_, _) => flyout.Hide();

        void Requesting(bool on)
        {
            title.Text = on ? $"Request changes on #{n}?" : $"{label} {numbers}?";
            mergeParts.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            feedback.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            actions.Children.Clear();
            if (on) { actions.Children.Add(back); actions.Children.Add(send); feedback.Focus(FocusState.Programmatic); }
            else { actions.Children.Add(request); actions.Children.Add(confirm); confirm.Focus(FocusState.Programmatic); }
        }
        request.Click += (_, _) => Requesting(true);
        back.Click += (_, _) => Requesting(false);
        // Sent in the background like a merge: the dialog closes, a Windows notification says how it went.
        send.Click += async (_, _) =>
        {
            var reason = feedback.Text.Trim();
            if (reason.Length == 0) { Toast(feedback, "Say what needs to change first", error: true); feedback.Focus(FocusState.Programmatic); return; }
            flyout.Hide();
            Toast(anchor, $"Requesting changes on #{n}…");
            try
            {
                await Task.Run(() => Prs.RequestChangesAsync(pr.Repo, n, reason, CancellationToken.None));
                Toasts.ShowText($"Changes requested on #{n}", $"{repoName} · {pr.Pr.Title}");
            }
            catch (Exception ex)
            {
                Log.Write($"request changes {repoName}#{n}: {ex.Message}");
                Toasts.ShowMergeFailed($"Couldn't request changes on #{n}", $"{repoName}: {FirstLine(ex.Message)}", pr);
            }
        };

        // The dialog closes at once and GitHub merges in the background; a Windows notification says how it went
        // (a failed one opens the pull request when clicked).
        var started = false; // a double click merges once
        async Task Merge()
        {
            if (started) return;
            started = true;
            var subject = prs.Count == 1 ? message.Text : null;
            var deleteBranch = delete.IsChecked == true;
            Remember(s => s.MergeMethod = method);
            flyout.Hide();
            Toast(anchor, $"Merging {numbers} in the background: a notification will say when it's done");
            var move = toQa.IsChecked == true && qa is { } next && issueKey is { } k ? (k, next) : ((string, Crew.Core.Jira.Transition)?)null;
            var done = new List<PrDetails>();
            foreach (var x in prs)
                if (await MergeInBackgroundAsync(x, method, deleteBranch, subject, move) is null) { done.Add(x); move = null; } // the task moves once
            if (done.Count > 0) merged(done);
        }
        confirm.Click += async (_, _) => await Merge();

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

        flyout.Opened += (_, _) =>
        {
            _ = ReadQaAsync();
            confirm.Focus(FocusState.Programmatic);
        };
        IssueDialog.CloseWhenHidden(flyout, anchor); // another tab shown: the page is hidden, not unloaded
        flyout.ShowAt(anchor);
    }

    /// <summary>
    /// "Close #n?": the merge button's Close, in the same flyout as a merge (repo, branch and target of each pull
    /// request), with an optional comment for GitHub. Closed in the background; a Windows notification says how it went.
    /// </summary>
    public static void ShowClose(FrameworkElement anchor, IReadOnlyList<PrDetails> prs, Action<IReadOnlyList<PrDetails>> closed)
    {
        var p = Theme.Current;
        if (prs.Count == 0) return;
        var numbers = string.Join(", ", prs.Select(x => "#" + x.Pr.Number));
        var comment = new TextBox
        {
            Header = "Comment (optional)",
            PlaceholderText = "Why it's closed, posted on GitHub",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 64,
            MaxHeight = 200,
        };
        var cancel = CrewButton("", "Cancel", text: true);
        var confirm = CrewButton("", "Close", primary: true);
        var buttons = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { cancel, confirm },
        };
        Grid.SetColumn(confirm, 1);
        confirm.HorizontalAlignment = HorizontalAlignment.Right;
        var where = new StackPanel { Spacing = 6 };
        foreach (var x in prs) where.Children.Add(Where(x, System.IO.Path.GetFileName(x.Repo.TrimEnd('\\', '/'))));
        var content = new StackPanel
        {
            Spacing = 12,
            Width = 420,
            Children =
            {
                new TextBlock { Text = $"Close {numbers} without merging?", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1), TextWrapping = TextWrapping.Wrap },
                where, comment, buttons,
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
        var started = false; // a double click closes once
        confirm.Click += async (_, _) =>
        {
            if (started) return;
            started = true;
            var text = comment.Text;
            flyout.Hide();
            Toast(anchor, $"Closing {numbers}…");
            var done = new List<PrDetails>();
            foreach (var x in prs)
            {
                var repoName = System.IO.Path.GetFileName(x.Repo.TrimEnd('\\', '/'));
                try
                {
                    await Task.Run(() => Prs.CloseAsync(x.Repo, x.Pr.Number, text, CancellationToken.None));
                    done.Add(x);
                    Toasts.ShowText($"Closed #{x.Pr.Number}", $"{repoName} · {x.Pr.Title}");
                }
                catch (Exception ex)
                {
                    Log.Write($"close {repoName}#{x.Pr.Number}: {ex.Message}");
                    Toasts.ShowMergeFailed($"Couldn't close #{x.Pr.Number}", $"{repoName}: {FirstLine(ex.Message)}", x);
                }
            }
            if (done.Count > 0) closed(done);
        };
        flyout.Opened += (_, _) => confirm.Focus(FocusState.Programmatic);
        IssueDialog.CloseWhenHidden(flyout, anchor);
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

    /// <summary>
    /// "→ dev", where a pull request goes: red with ⚠ for main/master, amber for staging/uat, the info colour otherwise,
    /// in bold and a size larger than other pills: it decides what merging does, so it's read without looking for it.
    /// </summary>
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
            _ => Pill(label, Theme.Soft(p.Info), Theme.B(Theme.TextOn(p.Info)), caps: false),
        };
        var t = (TextBlock)pill.Child;
        t.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        t.FontSize = 12;
        t.FontWeight = FontWeights.Bold;
        t.CharacterSpacing = 0;
        // A branch longer than its place ends in "…" (one line): cut off at the card's edge, or pushing a row out, before.
        t.TextWrapping = TextWrapping.NoWrap;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        pill.Padding = new Thickness(8, 2, 8, 3);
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
            PrReviewState.ReviewAgain => Pill("Review again", Theme.Soft(p.Warning), Theme.B(Theme.TextOn(p.Warning))),
            _ => Pill("Commented", Theme.B(p.Card2), Theme.B(p.Text2)),
        };
    }

    /// <summary>Under a Review again pill (design R4): why it's the reviewer's turn. Null for every other state.</summary>
    public static TextBlock? AgainNote(PrReviewer r) => r.State != PrReviewState.ReviewAgain ? null : new TextBlock
    {
        // A list reads only each PR's newest commit, so it knows there are new ones, not how many.
        Text = r.NewCommits == 0 ? "Asked again" : "New commits since the review",
        FontSize = 11.5,
        Foreground = Theme.B(Theme.Current.Text3),
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    // ---- Your own review (design R1-R3) ----------------------------------------------------------------------------------

    /// <summary>The links every pull request menu shares: Open on GitHub, and its Jira issue when its title or branch names one.</summary>
    public static IEnumerable<MenuFlyoutItem> PrLinks(PrDetails pr, FrameworkElement anchor)
    {
        yield return MenuItem("Open on GitHub", "\uE774", async () => { if (Uri.TryCreate(pr.Pr.Url, UriKind.Absolute, out var url)) await OpenLinkAsync(url); });
        if (PullRequests.IssueKeyOf(pr.Pr) is { } issue)
        {
            yield return MenuItem($"Open {issue}", "\uE8A5", () => IssueDialog.Show(anchor, issue));
        }
    }

    /// <summary>
    /// What every pull request menu offers on an open one, after its own items: your review (Approve, Request
    /// changes…), then Close pull request (<paramref name="closed"/> gets it once GitHub closed it). Nothing for a
    /// merged or closed one.
    /// </summary>
    public static IEnumerable<MenuFlyoutItemBase> PrActions(PrDetails pr, FrameworkElement anchor, Action<IReadOnlyList<PrDetails>> closed)
    {
        if (!pr.State.Equals("OPEN", StringComparison.OrdinalIgnoreCase)) yield break;
        yield return new MenuFlyoutSeparator();
        foreach (var item in ReviewItems(pr, anchor)) yield return item;
        yield return new MenuFlyoutSeparator();
        yield return MenuItem("Close pull request", "\uE711", () => ShowClose(anchor, [pr], closed));
    }

    /// <summary>A pull request you reviewed (repo folder, number): every view showing it reads it again.</summary>
    public static event Action<string, int>? Reviewed;

    /// <summary>
    /// Approve and Request changes… for one pull request, the same in every menu that has them (the Merge button's
    /// arrow, the Pull Requests rows, the Git tab's pull requests). Both send your GitHub review.
    /// </summary>
    public static IEnumerable<MenuFlyoutItem> ReviewItems(PrDetails pr, FrameworkElement anchor)
    {
        return
        [
            MenuItem("Approve", "\uE73E", async () => await ApproveAsync(anchor, pr)),
            MenuItem("Request changes\u2026", "\uE8F2", () => ShowRequestChanges(anchor, pr)),
        ];
    }

    /// <summary>Request changes (design R2): GitHub needs a comment, so the box won't send without one.</summary>
    public static void ShowRequestChanges(FrameworkElement anchor, PrDetails pr)
    {
        var p = Theme.Current;
        var comment = new TextBox
        {
            Header = "What to change",
            PlaceholderText = "Posted on GitHub as your review",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 88,
            MaxHeight = 220,
        };
        var cancel = CrewButton("", "Cancel", text: true);
        var confirm = CrewButton("", "Request changes", primary: true);
        confirm.IsEnabled = false;
        comment.TextChanged += (_, _) => confirm.IsEnabled = !string.IsNullOrWhiteSpace(comment.Text);
        var buttons = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } },
            Children = { cancel, confirm },
        };
        Grid.SetColumn(confirm, 1);
        confirm.HorizontalAlignment = HorizontalAlignment.Right;
        var content = new StackPanel
        {
            Spacing = 12,
            Width = 420,
            Children =
            {
                new TextBlock { Text = "Request changes", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) },
                Where(pr, System.IO.Path.GetFileName(pr.Repo.TrimEnd('\\', '/'))),
                comment,
                new TextBlock { Text = "The merge waits until you approve.", FontSize = 12, Foreground = Theme.B(p.Text3), TextWrapping = TextWrapping.Wrap },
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
        var started = false; // a double click sends once
        confirm.Click += async (_, _) =>
        {
            if (started || string.IsNullOrWhiteSpace(comment.Text)) return;
            started = true;
            var text = comment.Text;
            flyout.Hide();
            await SendReviewAsync(anchor, pr, approve: false, text);
        };
        flyout.Opened += (_, _) => comment.Focus(FocusState.Programmatic);
        IssueDialog.CloseWhenHidden(flyout, anchor);
        flyout.ShowAt(anchor);
    }

    /// <summary>Approve: your GitHub review, at once (no box: a comment is optional on GitHub).</summary>
    public static Task ApproveAsync(FrameworkElement anchor, PrDetails pr) => SendReviewAsync(anchor, pr, approve: true, null);

    private static async Task SendReviewAsync(FrameworkElement anchor, PrDetails pr, bool approve, string? comment)
    {
        var n = pr.Pr.Number;
        try
        {
            await Task.Run(() => Prs.ReviewAsync(pr.Repo, n, approve, comment, CancellationToken.None));
            Toast(anchor, approve ? $"Approved #{n}" : $"Requested changes on #{n}");
            Log.Write($"review {pr.Repo}#{n}: {(approve ? "approved" : "changes requested")}");
            Reviewed?.Invoke(pr.Repo, n);
            App.RefreshPullRequests();
        }
        catch (Exception ex)
        {
            Log.Write($"review {pr.Repo}#{n}: {ex.Message}");
            Toast(anchor, $"Couldn't {(approve ? "approve" : "request changes on")} #{n}: {FirstLine(ex.Message)}", error: true);
        }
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

    /// <summary>Asks GitHub again next time (a merge button's right-click).</summary>
    internal static void ForgetAllowed(string repo) => Allowed.Remove(repo);

    /// <summary>The methods GitHub allows in the repo, asked once while Crew runs.</summary>
    internal static Task<IReadOnlySet<string>> AllowedOf(string repo)
    {
        if (!Allowed.TryGetValue(repo, out var t) || t.IsFaulted)
            Allowed[repo] = t = Task.Run(() => Prs.AllowedAsync(repo, CancellationToken.None));
        return t;
    }

    private static readonly Dictionary<string, TaskCompletionSource<IReadOnlySet<string>>> Coming = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The Pull Requests page is about to read the repo, and its answer has the methods too: a merge button waits for it
    /// instead of asking GitHub itself. If it doesn't come (the read failed, or 20 s passed), the methods are asked for
    /// after all, so nothing waits for ever.
    /// </summary>
    internal static void AllowedComing(string repo)
    {
        if (Allowed.TryGetValue(repo, out var known) && !known.IsFaulted) return;
        var coming = Coming[repo] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Allowed[repo] = Task.Run(async () =>
        {
            try { return await coming.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { return await Prs.AllowedAsync(repo, CancellationToken.None); }
        });
    }

    /// <summary>The page's read came, with the repo's methods, or failed (null).</summary>
    internal static void AllowedCame(string repo, IReadOnlySet<string>? methods)
    {
        if (!Coming.Remove(repo, out var coming)) return;
        if (methods is null) coming.TrySetCanceled();
        else coming.TrySetResult(methods);
    }

    private static readonly HashSet<string> Merging = new(StringComparer.OrdinalIgnoreCase);

    private static string MergeKey(PrDetails pr) => $"{pr.Repo}#{pr.Pr.Number}";

    /// <summary>A merge of this pull request is running in the background.</summary>
    public static bool IsMerging(PrDetails pr)
    {
        lock (Merging) return Merging.Contains(MergeKey(pr));
    }

    /// <summary>An agent's merge (Crew's merge_pr tool): like the dialog's, keeping the branch. What happened, for the agent.</summary>
    /// <param name="head">The commit the person looked at on the phone: GitHub refuses when the branch moved since.</param>
    internal static async Task<string> MergeForAgentAsync(PrDetails pr, string method, string? head = null) =>
        await MergeInBackgroundAsync(pr, method, false, null, await MergeWatch.ToQaAsync(pr), head) is { } error
            ? $"Not merged: {error}"
            : $"Merged #{pr.Pr.Number} into {pr.Pr.Base}" + (PullRequests.IssueKeyOf(pr.Pr) is { } k ? $"; Crew moves {k} to QA when Jira allows it." : ".");

    /// <summary>Merges with gh off the UI thread, then notifies. Null when GitHub merged it, else why not. Never throws.</summary>
    /// <param name="toQa">The task and its move to QA, made once GitHub has merged.</param>
    private static async Task<string?> MergeInBackgroundAsync(PrDetails pr, string method, bool deleteBranch, string? subject,
        (string Key, Crew.Core.Jira.Transition Move)? toQa, string? head = null)
    {
        var n = pr.Pr.Number;
        var repoName = System.IO.Path.GetFileName(pr.Repo.TrimEnd('/', System.IO.Path.DirectorySeparatorChar));
        var key = MergeKey(pr);
        lock (Merging) if (!Merging.Add(key)) return $"a merge of #{n} is already running";
        try
        {
            await Task.Run(() => Prs.MergeAsync(pr.Repo, n, method, deleteBranch, subject, CancellationToken.None, head));
        }
        catch (Exception ex)
        {
            Log.Write($"merge {repoName}#{n}: {ex.Message}");
            Toasts.ShowMergeFailed($"Couldn't merge #{n}", $"{repoName}: {FirstLine(ex.Message)}", pr);
            return FirstLine(ex.Message);
        }
        finally { lock (Merging) Merging.Remove(key); }
        await AfterMergeAsync(pr, method switch
        {
            "squash" => $"#{n} squashed and merged into {pr.Pr.Base}",
            "rebase" => $"#{n} rebased and merged into {pr.Pr.Base}",
            _ => $"#{n} merged into {pr.Pr.Base}",
        }, null, toQa);
        return null;
    }

    /// <summary>
    /// What follows a merge, whoever merged it (GitHub through Crew, or a merge command, MergeWatch): the task's move to
    /// QA, the Windows notification, a fetch. Never throws.
    /// </summary>
    internal static async Task AfterMergeAsync(PrDetails pr, string title, string? by, (string Key, Crew.Core.Jira.Transition Move)? toQa)
    {
        var n = pr.Pr.Number;
        var repoName = System.IO.Path.GetFileName(pr.Repo.TrimEnd('/', System.IO.Path.DirectorySeparatorChar));
        var body = $"{repoName} · {pr.Pr.Title}" + (by is null ? "" : $"\nby {by}");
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
        Toasts.ShowText(title, body);
        _ = Task.Run(async () =>
        {
            try { await AppHost.Instance.Git.FetchNowAsync(pr.Repo, CancellationToken.None); }
            catch (Exception ex) { Log.Write($"merge {repoName}#{n}: fetch after merge: {ex.Message}"); }
        });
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
