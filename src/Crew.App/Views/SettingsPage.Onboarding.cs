using Crew.App.Services;
using Crew.Core.Settings;
using Crew.Core.Teams;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// First run: the settings Crew can't work without, one page per step (Relay, Microsoft Teams, Jira, team, project folders,
/// base branches, widgets), before the home page. The steps are the Settings page's own fields and checks, so the two
/// never differ. Each step is checked and saved on Next; Finish closes it only once every required step is set up.
/// </summary>
public sealed partial class SettingsPage
{
    private sealed record Step(string Id, string Glyph, string Short, string Title, string Intro, Func<UIElement> Body, Func<Task<string?>> Check, bool Optional = false, Func<bool>? Ready = null, string? Picture = null);

    private RelayStep? _relayStep;
    private Action? _allowNext;

    /// <summary>Made when it is shown: it looks at Relay right away.</summary>
    private RelayStep Relay()
    {
        if (_relayStep is not null) return _relayStep;
        _relayStep = new RelayStep(new RelayStart(_host.Secrets));
        _relayStep.Changed += () => _allowNext?.Invoke();
        return _relayStep;
    }

    private UIElement Wizard(IReadOnlyList<string> wanted)
    {
        var t = Theme.Current;
        var steps = Steps().Where(s => wanted.Contains(s.Id)).ToList();
        var index = 0;

        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        var title = new TextBlock { FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.B(t.Text1), TextWrapping = TextWrapping.Wrap };
        var intro = new TextBlock { FontSize = 14, Foreground = Theme.B(t.Text2), TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
        var count = new TextBlock { FontSize = 12.5, Foreground = Theme.B(t.Text3), CharacterSpacing = 40 };
        var body = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var status = new TextBlock { FontSize = 12.5, Foreground = Theme.B(t.Critical), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var back = CrewButton("", "Back", text: true);
        var skip = CrewButton("", "Skip", text: true);
        var next = CrewButton("", "Next", primary: true);
        var picture = new Image { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center };
        var working = false;
        void AllowNext() => next.IsEnabled = !working && steps[index].Ready?.Invoke() != false;

        // A pill per step: done ones ticked, the current one in the accent, the rest quiet.
        void RenderDots()
        {
            dots.Children.Clear();
            for (var i = 0; i < steps.Count; i++)
            {
                var done = i < index;
                var now = i == index;
                var color = now ? t.Accent : done ? t.Success : t.Text3;
                dots.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(10, 5, 12, 5),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Theme.B(now ? t.Accent : t.Border),
                    Background = now ? Theme.Soft(t.Accent) : Theme.B(t.Card),
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 7,
                        Children =
                        {
                            new FontIcon { Glyph = done ? "" : steps[i].Glyph, FontSize = 12, Foreground = Theme.B(color), VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = steps[i].Short, FontSize = 12.5, Foreground = Theme.B(now ? t.Text1 : t.Text2), VerticalAlignment = VerticalAlignment.Center },
                        },
                    },
                });
            }
        }

        void Show()
        {
            var step = steps[index];
            RenderDots();
            count.Text = $"STEP {index + 1} OF {steps.Count}" + (step.Optional ? " · OPTIONAL" : "");
            title.Text = step.Title;
            picture.Visibility = step.Picture is null ? Visibility.Collapsed : Visibility.Visible;
            if (step.Picture is { } file) picture.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(file));
            intro.Text = step.Intro;
            body.Content = step.Body();
            status.Text = "";
            back.Visibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
            skip.Visibility = step.Optional ? Visibility.Visible : Visibility.Collapsed;
            SetLabel(next, index == steps.Count - 1 ? "Finish" : "Next");
            AllowNext();
        }

        async Task Advance(bool skipping)
        {
            var step = steps[index];
            working = true;
            next.IsEnabled = back.IsEnabled = skip.IsEnabled = false;
            status.Foreground = Theme.B(t.Text2);
            status.Text = skipping ? "" : "Checking…";
            try
            {
                if (!skipping && await step.Check() is { } problem)
                {
                    status.Foreground = Theme.B(t.Critical);
                    status.Text = problem;
                    return;
                }
                if (skipping || step.Optional || step.Id == Onboarding.Branches)
                    if (!_s.OnboardedSteps.Contains(step.Id)) _s.OnboardedSteps.Add(step.Id);
                if (index == steps.Count - 1)
                {
                    await FinishAsync();
                    return;
                }
                status.Text = "Saving…";
                if (!await SaveAsync(close: false))
                {
                    status.Foreground = Theme.B(t.Critical);
                    status.Text = _saveResult.Text;
                    return;
                }
                // No project folders: there are no branches to ask about.
                index++;
                while (index < steps.Count && steps[index].Id == Onboarding.Branches && ProjectLines().Count == 0) index++;
                if (index >= steps.Count)
                {
                    await FinishAsync();
                    return;
                }
                Show();
            }
            finally
            {
                working = false;
                back.IsEnabled = skip.IsEnabled = true;
                AllowNext();
            }
        }

        // Finish: saved, then closed only when every required step is set up in what was saved. A required step still
        // missing (one this run didn't include, or a check the saved settings don't agree with) is shown instead.
        async Task FinishAsync()
        {
            status.Foreground = Theme.B(t.Text2);
            status.Text = "Saving…";
            if (!await SaveAsync(close: false))
            {
                status.Foreground = Theme.B(t.Critical);
                status.Text = _saveResult.Text;
                return;
            }
            var missing = Onboarding.RequiredMissing(_s, _host.Secrets.Get(SecretNames.Jira) is not null, _host.Secrets.Get(SecretNames.Relay) is not null);
            if (missing.Count == 0)
            {
                CloseRequested?.Invoke();
                return;
            }
            steps = Steps().Where(s => wanted.Contains(s.Id) || missing.Contains(s.Id)).ToList();
            index = Math.Max(0, steps.FindIndex(s => s.Id == missing[0]));
            Show();
            status.Foreground = Theme.B(t.Critical);
            status.Text = $"{steps[index].Short} isn't set up yet: Crew can't work without it.";
        }

        next.Click += async (_, _) => await Advance(skipping: false);
        skip.Click += async (_, _) => await Advance(skipping: true);
        back.Click += (_, _) =>
        {
            if (index == 0) return;
            index--;
            while (index > 0 && steps[index].Id == Onboarding.Branches && ProjectLines().Count == 0) index--;
            Show();
        };

        var head = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Set up Crew", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.B(t.AccentText), HorizontalAlignment = HorizontalAlignment.Center },
                dots,
            },
        };
        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.B(t.Border),
            Background = Theme.B(t.Card),
            Padding = new Thickness(32, 28, 32, 28),
            Child = new StackPanel { Spacing = 14, Children = { count, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { picture, title } }, intro, new Border { Height = 4 }, body } },
        };
        var page = new StackPanel { Spacing = 24, MaxWidth = 760, Padding = new Thickness(24, 28, 24, 24), Children = { head, card } };
        var scroll = new ScrollViewer
        {
            Content = Centred(page),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
        };

        var footer = new Grid { ColumnSpacing = 8, Padding = new Thickness(24, 12, 24, 16), MaxWidth = 808 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(status, 1);
        Grid.SetColumn(skip, 2);
        Grid.SetColumn(next, 3);
        footer.Children.Add(back);
        footer.Children.Add(status);
        footer.Children.Add(skip);
        footer.Children.Add(next);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(footer, 1);
        root.Children.Add(scroll);
        root.Children.Add(footer);
        _allowNext = AllowNext;
        Show();
        return root;
    }

    /// <summary>A CrewButton's label (its second child), upper-cased like CrewButton does.</summary>
    private static void SetLabel(Button b, string label)
    {
        if (b.Content is StackPanel { Children: [_, TextBlock text] }) text.Text = label.ToUpperInvariant();
    }

    private static TextBlock Note(string text) => new()
    {
        Text = text,
        FontSize = 13,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Theme.B(Theme.Current.Text2),
    };

    /// <summary>A warning box: what won't work without this step, with the buttons that fix it under the words.</summary>
    private static Border Warning(string text, params Button[] actions)
    {
        var words = new StackPanel
        {
            Spacing = 10,
            Children = { new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Theme.B(Theme.Current.Text1), MaxWidth = 600 } },
        };
        if (actions.Length > 0) words.Children.Add(Row(actions));
        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Background = Theme.Soft(Theme.Current.Warning),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.B(Theme.Current.Warning, 0x55),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children =
                {
                    new FontIcon { Glyph = "\uE7BA", FontSize = 14, Foreground = Theme.B(Theme.Current.Warning), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) },
                    words,
                },
            },
        };
    }

    /// <summary>
    /// Setup's word on the Microsoft Teams app (<see cref="TeamsApp"/>): nothing while Windows has an app for msteams:
    /// links, or can't say; else that meetings and chats open in the browser, with Get Teams (Microsoft's download page,
    /// in the browser) and Retry. Windows is asked again each time the step shows and on Retry, as Teams can be installed
    /// while setup is open; the box shows or hides in place.
    /// </summary>
    private static Border TeamsAppNote()
    {
        var get = CrewButton("\uE896", "Get Teams");
        var retry = CrewButton("\uE72C", "Retry", text: true);
        var box = Warning(TeamsApp.Note(false)!, get, retry);
        void Set(bool? found) => box.Visibility = TeamsApp.Missing(found) ? Visibility.Visible : Visibility.Collapsed;
        Set(Requirements.TeamsAppKnown); // the last answer while Windows is asked again: no box popping in and out
        async Task CheckAsync(bool said)
        {
            retry.IsEnabled = false;
            try
            {
                var found = await Requirements.TeamsAppAsync(recheck: true);
                Set(found);
                if (said) Toast(retry, TeamsApp.Checked(found), error: found is null);
            }
            finally { retry.IsEnabled = true; }
        }
        get.Click += async (_, _) => await OpenInBrowserAsync(new Uri(TeamsApp.Download));
        retry.Click += async (_, _) => await CheckAsync(said: true);
        _ = CheckAsync(said: false);
        return box;
    }

    /// <summary>Moves a field out of whatever panel held it on an earlier visit, so it can be shown again.</summary>
    private static T Free<T>(T e) where T : FrameworkElement
    {
        if (e.Parent is Panel p) p.Children.Remove(e);
        else if (e.Parent is ContentControl c) c.Content = null;
        else if (e.Parent is Border b) b.Child = null;
        return e;
    }

    private static StackPanel Fields(params UIElement[] children)
    {
        var p = new StackPanel { Spacing = 14 };
        foreach (var c in children) p.Children.Add(c is FrameworkElement f ? Free(f) : c);
        return p;
    }

    private IEnumerable<Step> Steps()
    {
        yield return new Step(Onboarding.Ai, "\uE99A", "Relay", "Crew uses Relay for AI",
            "Relay is a small free app that connects Crew to the AI on this PC, such as Claude or Codex. Crew needs it for Ask AI, reviews and summaries. "
                + (RelayStart.Here ? "It is on this PC, so Setup only connects it." : "Setup downloads and installs it for you."),
            () => Relay().Root,
            () =>
            {
                if (_relayStep is not { Ready: true } relay) return Task.FromResult<string?>("Press Setup first.");
                if (_s.AiChain.Count == 0)
                {
                    // No models picked yet: what was found, in order. Not Relay's own route after them: a new Relay has none for Crew.
                    _chain = relay.Found.Select(f => f.Model).ToList();
                    _fallback.IsOn = false;
                }
                return Task.FromResult<string?>(null);
            },
            Ready: () => _relayStep is { Ready: true }, Picture: "ms-appx:///Assets/relay.png");

        yield return new Step(Onboarding.Teams, "", "Teams", "Connect Microsoft Teams",
            "Your work Microsoft account, to clock in and out from Crew's top bar and to count working hours in the monthly reports. Windows keeps the sign-in; Crew never sees your password. Then pick the team whose Shifts schedule you clock into.",
            () =>
            {
                var connect = CrewButton("", _teamsAccount.Length == 0 ? "Connect" : "Switch account", primary: _teamsAccount.Length == 0);
                // Which team: asked as soon as the account is connected (the clock needs the team's Shifts schedule).
                var which = new StackPanel
                {
                    Spacing = 8,
                    Visibility = _teamsAccount.Length > 0 ? Visibility.Visible : Visibility.Collapsed,
                    Children =
                    {
                        new TextBlock { Text = "Which team do you clock into?", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                        Note("Clock in and out won't work without it: the time card lives in that team's Shifts schedule."),
                        Free((FrameworkElement)_teamsTeam.Root),
                    },
                };
                connect.Click += async (_, _) =>
                {
                    await TeamsConnectAsync();
                    if (_teamsAccount.Length == 0) return;
                    // Usually the same work address as Atlassian: the Jira step starts with it filled in.
                    if (_email.Text.Trim().Length == 0 && _teamsAccount.Contains('@')) _email.Text = _teamsAccount;
                    SetLabel(connect, "Switch account");
                    which.Visibility = Visibility.Visible;
                    if (_teamsTeam.Selected.Length == 0 && _teamsList.Count > 1) _teamsTeam.Open(); // the choice, straight away
                    _teamsResult.Text = _teamsTeam.Selected.Length > 0 ? $"Connected as {_teamsAccount}." : $"Connected as {_teamsAccount}. Now pick your team.";
                };
                return Fields(Row(connect, Free(_teamsResult)), which, TeamsAppNote());
            },
            () => Task.FromResult(
                _teamsAccount.Length == 0 ? "Connect your Microsoft account first."
                : _teamsTeam.Selected.Length == 0 ? "Pick the team you clock into: clock in won't work without it."
                : null));

        yield return new Step(Onboarding.Chat, ChatGlyphs.Message, "Chat", "Allow Teams chat",
            "Your Teams chats in Crew: read and answer them beside your issues, and start a chat with a teammate from their name. Microsoft asks you once to let Crew use your chats; Crew never sees your password.",
            () =>
            {
                var allow = CrewButton(ChatGlyphs.Message, TeamsChat.AllowedNow ? "Allowed" : "Allow chat", primary: !TeamsChat.AllowedNow);
                allow.Click += async (_, _) =>
                {
                    if (!TeamsClock.Connected) { Toast(allow, "Connect your Microsoft account in the Teams step first", error: true); return; }
                    allow.IsEnabled = false;
                    try
                    {
                        await TeamsChat.Instance.ConnectAsync();
                        if (TeamsChat.AllowedNow) SetLabel(allow, "Allowed");
                        else Toast(allow, TeamsChat.Instance.Error ?? "Microsoft didn't allow chat", error: true);
                    }
                    finally { allow.IsEnabled = true; }
                };
                return Fields(Row(allow));
            },
            async () => !TeamsClock.Connected ? "Connect your Microsoft account in the Teams step first."
                : await TeamsChat.AllowedAsync() ? null
                : "Allow chat first: Crew can't show your Teams chats without it.");

        yield return new Step(Onboarding.Jira, "", "Jira", "Connect to Jira",
            "Your Atlassian site, the email you sign in with, and an API token: Create token opens the page, pick Create API token there (not the one \"with scopes\") and paste it. Project keys are the boards Crew watches, for example INSTRUCT.",
            () =>
            {
                var test = CrewButton("", "Test");
                test.Click += async (_, _) => await TestJiraAsync();
                // The token box with Create token beside it, on the box's line (under its label).
                var token = new Grid { ColumnSpacing = 12 };
                token.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                token.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                _token.Width = double.NaN;
                token.Children.Add(Free(_token));
                var create = CreateTokenButton();
                create.VerticalAlignment = VerticalAlignment.Bottom;
                Grid.SetColumn(create, 1);
                token.Children.Add(create);
                return Fields(_baseUrl, _email, token, _projects, Row(test, Free(_jiraResult)));
            },
            async () =>
            {
                if (!Uri.TryCreate(_baseUrl.Text.Trim(), UriKind.Absolute, out _)) return "The Jira site must be a URL, e.g. https://company.atlassian.net.";
                if (SplitList(_projects.Text).Count == 0) return "Add at least one project key.";
                return await TestJiraAsync() ? null : _jiraResult.Text;
            });

        yield return new Step(Onboarding.Team, "", "Team", "Load your team",
            "Tick the people you lead. Crew watches their work on the board, alerts you about it, and scores it in the monthly reports. You can shorten names and put people in groups.",
            () =>
            {
                var load = CrewButton("", "Load team");
                load.Click += async (_, _) => await LoadTeamAsync();
                if (_team.Count == 0) _ = LoadTeamAsync(); // straight away: the Jira step just passed
                return Fields(Row(load, Free(_teamResult)), _teamRows);
            },
            () => Task.FromResult(_team.Any(m => m.Check.IsChecked == true) ? null : "Tick at least one person."));

        yield return new Step(Onboarding.Projects, "", "Projects", "Your project folders",
            "The folders where your code is cloned, one per line. Crew reads their git history for each issue and opens your coding agent in them.",
            () =>
            {
                var add = CrewButton("", "Add");
                add.Click += async (_, _) => await AddProjectAsync();
                var check = CrewButton("", "Check");
                check.Click += async (_, _) => await CheckGitAsync();
                return Fields(
                    Warning("Optional, but without project folders git won't work in Crew (branches, merges, what shipped) and neither will Create git branch or Plan with AI. You can add them later in Settings → Projects."),
                    _projectPaths, Row(add, check, Free(_gitResult)),
                    Note("The coding agent Plan with AI opens, and the command that starts it when it isn't just the agent's name (e.g. claude-work)."),
                    Row(Free(_agentProvider), Free(_agentRunner)));
            },
            () => Task.FromResult(ProjectLines().Count == 0 ? "Add a folder, or Skip." : null),
            Optional: true);

        yield return new Step(Onboarding.Branches, "", "Branches", "Base branches",
            "The branches new work branches are made from, in the order you merge through them (for example dev, uat, app). Crew also checks whether an issue's work has reached each of them.",
            () =>
            {
                var detect = CrewButton("", "Detect");
                detect.Click += async (_, _) => await DetectBranchesAsync(detect);
                if (_baseBranches.Text.Trim() is "" or "main") _ = DetectBranchesAsync(detect); // nothing chosen yet: look straight away
                return Fields(_baseBranches, Row(detect, Free(_branchResult)));
            },
            () => Task.FromResult(SplitList(_baseBranches.Text).Count == 0 ? "Add at least one branch." : null));

        yield return new Step(Onboarding.Widgets, "", "Widgets", "Widgets",
            "Widgets are small apps in their own pinned tabs, next to Home. Install a ready-made one now, and pick the agent that builds new ones when you ask from the + tab. You can do both later in Settings.",
            () => Fields(
                Labelled("Widget builder (the agent that builds widgets from the + tab)", Free((FrameworkElement)_widgetBuilder.Root)),
                GalleryCards.Build(onboarding: true)),
            () => Task.FromResult<string?>(null),
            Optional: true);
    }
}
