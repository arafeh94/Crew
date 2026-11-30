using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Crew.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>One AI-chosen action, normalised for the UI (from an action card or the issue window).</summary>
public record ActionSpec(string Type, string Label, string? Reason, string? Comment, string? Transition, TeamMember? Assignee);

/// <summary>Builds the control for an action and runs it through <see cref="AppHost"/>. Nothing runs until the lead clicks.</summary>
public static class ActionControls
{
    /// <param name="issueKey">The issue (null for person cards).</param>
    /// <param name="person">The card's person (for assign_work / new_task).</param>
    /// <param name="onDone">Called with a short message after the action succeeded.</param>
    /// <param name="newTaskFor">Fills the New issue box.</param>
    public static UIElement Build(ActionSpec a, string? issueKey, TeamMember? person, Action<string> onDone, Action<string>? newTaskFor, bool primary)
    {
        var host = AppHost.Instance;
        var status = Text("", "CaptionTextBlockStyle", "SystemFillColorCriticalBrush");
        status.Visibility = Visibility.Collapsed;
        void ShowError(string message)
        {
            status.Text = message;
            status.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }
        var busy = new ProgressRing { IsActive = false, Width = 16, Height = 16 };
        var panel = new StackPanel { Spacing = 6 };
        if (!string.IsNullOrWhiteSpace(a.Reason)) panel.Children.Add(Text(a.Reason, "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"));

        Button MakeButton(string label)
        {
            var glyph = a.Type switch
            {
                SupportedActions.Comment => "\uE724",      // send
                SupportedActions.Transition => "\uE8FB",   // accept
                SupportedActions.Assign => "\uE8FA",       // add friend
                SupportedActions.Unassign => "\uE8F8",     // block contact
                SupportedActions.AssignWork => "\uE8FA",
                SupportedActions.NewTask => "\uE710",      // add
                _ => "\uE76C",
            };
            var b = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { new FontIcon { Glyph = glyph, FontSize = 12 }, new TextBlock { Text = label, FontSize = 13 } },
                },
                Padding = new Thickness(10, 4, 12, 5),
                MinHeight = 0,
                VerticalAlignment = VerticalAlignment.Center,
            };
            return primary ? Primary(b) : b;
        }

        async Task Run(Button b, Func<Task<string>> work)
        {
            b.IsEnabled = false;
            busy.IsActive = true;
            ShowError("");
            try { onDone(await work()); }
            catch (JiraException ex) { ShowError(ex.Message); }
            catch (HttpRequestException ex) { ShowError("Can't reach Jira: " + ex.Message); }
            catch (Exception ex) { ShowError(ex.Message); }
            finally
            {
                b.IsEnabled = true;
                busy.IsActive = false;
            }
        }

        StackPanel Row(params UIElement[] items)
        {
            var r = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var i in items) r.Children.Add(i);
            r.Children.Add(busy);
            return r;
        }

        switch (a.Type)
        {
            case SupportedActions.Comment when issueKey is not null:
            {
                var text = new TextBox
                {
                    Text = a.Comment ?? "",
                    PlaceholderText = "Write a comment. Type @name to tag someone.",
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    MinHeight = 84,
                    Padding = new Thickness(12, 8, 12, 8),
                };
                var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                void UpdateTags()
                {
                    chips.Children.Clear();
                    var who = CommentService.Mentioned(text.Text, host.Settings.Team);
                    if (who.Count == 0) { chips.Children.Add(Text("No one tagged", "CaptionTextBlockStyle", "TextFillColorTertiaryBrush")); return; }
                    chips.Children.Add(Text("Notifies", "CaptionTextBlockStyle", "TextFillColorSecondaryBrush"));
                    foreach (var m in who) chips.Children.Add(Chip(m.DisplayName));
                }
                text.TextChanged += (_, _) => UpdateTags();
                UpdateTags();
                var b = MakeButton(a.Label);
                b.Click += async (_, _) => await Run(b, async () =>
                {
                    var posted = await host.PostCommentAsync(issueKey, text.Text, CancellationToken.None);
                    return $"Comment posted on {posted.IssueKey}.";
                });
                var bottom = new Grid { ColumnSpacing = 12 };
                bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                bottom.Children.Add(chips);
                var right = Row(b);
                Grid.SetColumn(right, 1);
                bottom.Children.Add(right);
                panel.Children.Add(text);
                panel.Children.Add(bottom);
                break;
            }
            case SupportedActions.Transition when issueKey is not null && a.Transition is { } target:
            {
                var b = MakeButton(a.Label);
                b.Click += async (_, _) => await Run(b, async () =>
                {
                    var t = await host.TransitionAsync(issueKey, target, CancellationToken.None);
                    return $"{issueKey} moved to {t.ToStatus}.";
                });
                panel.Children.Add(Row(b));
                break;
            }
            case SupportedActions.Assign when issueKey is not null && a.Assignee is { } member:
            {
                var b = MakeButton(a.Label);
                b.Click += async (_, _) => await Run(b, async () =>
                {
                    await host.AssignAsync(issueKey, member, CancellationToken.None);
                    return $"{issueKey} assigned to {member.DisplayName}.";
                });
                panel.Children.Add(Row(b));
                break;
            }
            case SupportedActions.Unassign when issueKey is not null:
            {
                var b = MakeButton(a.Label);
                b.Click += async (_, _) => await Run(b, async () =>
                {
                    await host.UnassignAsync(issueKey, CancellationToken.None);
                    return $"{issueKey} unassigned.";
                });
                panel.Children.Add(Row(b));
                break;
            }
            case SupportedActions.AssignWork when person is not null:
            {
                var pick = new ComboBox { PlaceholderText = "Loading unassigned To Do issues…", HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false };
                pick.Loaded += async (_, _) =>
                {
                    if (pick.Items.Count > 0) return;
                    try
                    {
                        var list = await host.UnassignedAsync(CancellationToken.None);
                        foreach (var i in list)
                            pick.Items.Add(new ComboBoxItem { Content = $"{i.Key}  {i.Summary}{(i.Priority is { } p ? "  ·  " + p : "")}", Tag = i.Key });
                        pick.PlaceholderText = list.Count == 0 ? "No unassigned To Do issues" : "Pick an issue";
                        pick.IsEnabled = list.Count > 0;
                    }
                    catch (Exception ex) { pick.PlaceholderText = "Couldn't load issues"; ShowError(ex.Message); }
                };
                var b = MakeButton(a.Label);
                b.Click += async (_, _) =>
                {
                    if ((pick.SelectedItem as ComboBoxItem)?.Tag is not string key) { ShowError("Pick an issue first."); return; }
                    await Run(b, async () =>
                    {
                        await host.AssignAsync(key, person, CancellationToken.None);
                        return $"{key} assigned to {person.DisplayName}.";
                    });
                };
                panel.Children.Add(pick);
                panel.Children.Add(Row(b));
                break;
            }
            case SupportedActions.NewTask when person is not null:
            {
                var handle = Handles.For(host.Settings.Team).FirstOrDefault(kv => kv.Value.AccountId == person.AccountId).Key
                             ?? person.DisplayName.Split(' ', '.', '_')[0].ToLowerInvariant();
                var b = MakeButton(a.Label);
                b.Click += (_, _) =>
                {
                    newTaskFor?.Invoke($"@task @{handle} \"");
                    onDone($"Describe the task for {person.DisplayName} in the New issue box.");
                };
                panel.Children.Add(Row(b));
                break;
            }
            default:
                return panel; // not runnable here
        }
        panel.Children.Add(status);
        return panel;
    }

    /// <summary>A small name chip (e.g. who a comment will notify).</summary>
    public static Border Chip(string name) => new()
    {
        Background = Brush("CrewChipBackground"),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(8, 1, 8, 2),
        Child = new TextBlock { Text = "@" + name, FontSize = 12, Foreground = Brush("CrewChipForeground") },
    };

    public static TeamMember? Member(string? name) => name is null ? null : InsightService.FindMember(name, AppHost.Instance.Settings.Team);
}
