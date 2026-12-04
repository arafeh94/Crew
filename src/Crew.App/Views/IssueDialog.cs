using Crew.App.Services;
using Crew.Core.Board;
using Crew.Core.Jira;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// A Jira issue in a popup under what was clicked (a pull request's title that names it): type, status, title,
/// assignee, reporter, description and comments, and a box to post a comment. The icon at the top opens the issue in a
/// Crew tab; a click outside closes the popup.
/// </summary>
public static class IssueDialog
{
    public static void Show(FrameworkElement anchor, string key)
    {
        var body = new StackPanel { Spacing = 16, Children = { Bone(160, 14), Bone(420, 22), SkeletonLines(6) } };
        var flyout = new Flyout
        {
            Content = new ScrollViewer
            {
                Content = body,
                Width = 600,
                MaxHeight = 560,
                Padding = new Thickness(0, 0, 14, 0),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                BasedOn = FlyoutBase(),
                Setters =
                {
                    new Setter(FrameworkElement.MaxWidthProperty, 660),
                    new Setter(FrameworkElement.MaxHeightProperty, 620),
                    new Setter(Control.PaddingProperty, new Thickness(20, 16, 6, 16)),
                },
            },
        };
        var cts = new CancellationTokenSource();
        flyout.Closed += (_, _) => cts.Cancel();
        _ = FillAsync(flyout, body, key, anchor, cts.Token);
        flyout.ShowAt(anchor);
    }

    private static async Task FillAsync(Flyout dialog, StackPanel body, string key, FrameworkElement anyInWindow, CancellationToken ct)
    {
        var host = AppHost.Instance;
        IssueDetail issue;
        try { issue = await Task.Run(() => host.Jira.GetIssueAsync(key, ct), ct); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            Log.Write($"issue dialog {key}: {ex.Message}");
            dialog.Hide();
            Toast(anyInWindow, $"Couldn't load {key}: {FirstLine(ex.Message)}", error: true);
            return;
        }
        if (ct.IsCancellationRequested) return;
        var p = Theme.Current;
        body.Children.Clear();

        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        chips.Children.Add(new TextBlock { Text = issue.Key, FontSize = 13, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center });
        if (issue.Type is { Length: > 0 } type) chips.Children.Add(MergeDialog.Pill(type, Theme.B(p.Card2), Theme.B(p.Text2), caps: false));
        chips.Children.Add(MergeDialog.Pill(issue.Status, Theme.Soft(p.Accent), Theme.B(p.AccentText), caps: false));
        var open = IconButton("\uE8A7", $"Open {key} in a tab");
        open.Click += (_, _) => { dialog.Hide(); App.OpenIssue(key); };
        var top = new Grid { ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }, new ColumnDefinition { Width = GridLength.Auto } } };
        top.Children.Add(chips);
        chips.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(open, 1);
        top.Children.Add(open);
        var title = new TextBlock { Text = issue.Summary, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(p.Text1) };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        var people = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 32, Children = { Person("Assignee", issue.Assignee), Person("Reporter", issue.Reporter) } };
        body.Children.Add(new StackPanel { Spacing = 8, Children = { top, title, people } });

        void Failed(string message) => Toast(anyInWindow, message, error: true);
        var attachments = issue.Attachments ?? [];
        body.Children.Add(Section("Description"));
        body.Children.Add(issue.Description.Trim().Length == 0
            ? Dim("No description.")
            : RichText.Render(issue.Description, attachments, [], Failed, null, key));

        body.Children.Add(Section(issue.CommentTotal == 1 ? "1 comment" : $"{issue.CommentTotal} comments"));
        var comments = new StackPanel { Spacing = 14 };
        foreach (var c in issue.Comments) comments.Children.Add(Comment(c.Author?.DisplayName, c.Created, RichText.Render(c.Text, attachments, [], Failed, null, key)));
        if (issue.Comments.Count == 0) comments.Children.Add(Dim("No comments yet."));
        else if (issue.CommentTotal > issue.Comments.Count) comments.Children.Add(Dim($"{issue.CommentTotal - issue.Comments.Count} older ones in the issue."));
        body.Children.Add(comments);
        body.Children.Add(CommentBox(key, comments, anyInWindow));
    }

    /// <summary>A box to comment (@names mention, a long paste can become a file) and Comment.</summary>
    private static UIElement CommentBox(string key, StackPanel comments, FrameworkElement anyInWindow)
    {
        var box = new TextBox { PlaceholderText = "Add a comment", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, MaxHeight = 220 };
        AutomationProperties.SetName(box, $"Comment on {key}");
        var files = new List<UploadFile>();
        box.Paste += async (_, e) =>
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text)) return;
            e.Handled = true;
            PasteText(box, await content.GetTextAsync(), added =>
            {
                files.AddRange(added);
                Toast(anyInWindow, $"Attached {string.Join(", ", added.Select(f => f.FileName))}");
            });
        };
        var post = CrewButton("\uE724", "Comment", primary: true);
        post.HorizontalAlignment = HorizontalAlignment.Right;
        post.Click += async (_, _) =>
        {
            var text = box.Text.Trim();
            if (text.Length == 0 && files.Count == 0) { box.Focus(FocusState.Programmatic); return; }
            post.IsEnabled = box.IsEnabled = false;
            try
            {
                var attach = files.Count > 0 ? files.ToList() : null;
                await AppHost.Instance.PostCommentAsync(key, text, CancellationToken.None, attach);
                if (comments.Children.Count == 1 && comments.Children[0] is TextBlock) comments.Children.Clear(); // "No comments yet."
                comments.Children.Add(Comment("You", DateTimeOffset.Now, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }));
                box.Text = "";
                files.Clear();
                Toast(anyInWindow, $"Commented on {key}");
            }
            catch (Exception ex)
            {
                Log.Write($"issue dialog {key}: comment: {ex.Message}");
                Toast(anyInWindow, $"Couldn't comment on {key}: {FirstLine(ex.Message)}", error: true);
            }
            finally { post.IsEnabled = box.IsEnabled = true; }
        };
        return new StackPanel { Spacing = 8, Children = { box, post } };
    }

    private static UIElement Person(string role, JiraUser? who)
    {
        var p = Theme.Current;
        var name = who?.DisplayName ?? "Unassigned";
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(Avatar(who?.DisplayName, 24));
        line.Children.Add(new TextBlock { Text = name, FontSize = 13.5, Foreground = Theme.B(who is null ? p.Text2 : p.Text1), VerticalAlignment = VerticalAlignment.Center });
        var cell = new StackPanel { Spacing = 4, Children = { Dim(role), line } };
        AutomationProperties.SetName(cell, $"{role}: {name}");
        return cell;
    }

    private static UIElement Comment(string? author, DateTimeOffset at, UIElement text)
    {
        var p = Theme.Current;
        var g = new Grid { ColumnSpacing = 10, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) } } };
        var avatar = Avatar(author, 28);
        avatar.VerticalAlignment = VerticalAlignment.Top;
        g.Children.Add(avatar);
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        head.Children.Add(new TextBlock { Text = author ?? "Someone", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) });
        head.Children.Add(Dim(BoardView.Ago(at, DateTimeOffset.Now)));
        var lines = new StackPanel { Spacing = 4, Children = { head, text } };
        Grid.SetColumn(lines, 1);
        g.Children.Add(lines);
        return g;
    }

    private static TextBlock Section(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = 50,
        Foreground = Theme.B(Theme.Current.Text2),
        Margin = new Thickness(0, 6, 0, 0),
    };

    private static TextBlock Dim(string text) => new() { Text = text, FontSize = 13, Foreground = Theme.B(Theme.Current.Text2), TextWrapping = TextWrapping.Wrap };

    private static string FirstLine(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? s;
}
