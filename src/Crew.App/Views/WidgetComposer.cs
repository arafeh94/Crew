using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The widget builder's start ("What should your next widget do?"): a prompt box that grows from 2 to 6 lines, context
/// chips that say what the widget works with (+ Jira: a project or issue, + AWS logs: one of Connect's log groups,
/// and a folder given to the widget when an example needs one), Ctrl+Enter or Build it, and three example chips that roll through
/// <see cref="WidgetIdeas"/>: a click puts the idea's full request in the box (it doesn't send it) and turns on the chips it needs (+ AWS logs, a folder). <see cref="WidgetPage"/> runs the request as an agent round, as before.
/// Self heal and Idea! switch the box from a widget to a change of Crew's own code (<see cref="AppChanges"/>): Self heal
/// reads Crew's log and fixes what it shows (the box is optional: extra instructions or a problem to fix), Idea! builds
/// the feature the box describes. The page stays as it is: only the picked chip lights, and the box's hint and the
/// Build button's word follow. Pasted or dropped screenshots and files attach, listed under the box.
/// </summary>
internal sealed class WidgetComposer
{
    /// <summary>What a chip added: its label on the chip, and the line the agent reads.</summary>
    /// <param name="WidgetOnly">Only means something to a widget (AWS logs): left out of a Self heal or Idea! request.</param>
    /// <param name="Kind">"jira", "aws" or "folder": which + chip added it.</param>
    /// <param name="FromIdea">Turned on by an example chip, not by hand: the next example drops it if it doesn't need it.</param>
    private sealed record Context(string Label, string Text, string? Folder = null, bool WidgetOnly = false, string Kind = "", bool FromIdea = false);

    private const double LineHeight = 22;

    // The example chips: three ideas from WidgetIdeas at a time; every RollEvery the next chip in turn takes a new one,
    // so each chip changes every 3 × RollEvery and never two at once.
    private const int Rolling = 3;
    private static readonly TimeSpan RollEvery = TimeSpan.FromSeconds(2.5);
    private readonly WidgetIdeas.Idea[] _ideas = new WidgetIdeas.Idea[Rolling];
    private readonly TextBlock[] _ideaLabels = new TextBlock[Rolling];
    private readonly Button[] _ideaChips = new Button[Rolling];
    private readonly Storyboard?[] _ideaMoves = new Storyboard?[Rolling];
    private readonly List<WidgetIdeas.Idea> _ideaOrder;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _roll;
    private int _nextIdea, _nextSlot;
    private bool _overIdeas, _ideaFocused;

    private readonly List<Context> _contexts = [];
    private readonly PullRequestsPage.WrapRow _chips = new() { Spacing = 8, LineSpacing = 8 };
    private readonly Button _addJira, _addAws, _selfHeal, _idea;

    /// <summary>Fits the footer to one line: hides Ctrl + Enter when it would push the chips onto a second.</summary>
    private Action _fitFooter = () => { };
    /// <summary>The builder agent's name in the line under the title.</summary>
    private readonly TextBlock _agentName;
    private double _hintWidth;
    private readonly SearchPicker _jira = new("\uE8A5", "Find a project or issue") { Command = true };
    private readonly SearchPicker _aws = new("\uE9D9", "Find a log group") { Command = true };
    private bool _issuesLoaded;
    // The log-group list was opened by an example chip: what's picked there counts as the example's.
    private bool _awsForIdea;

    // What a mode changes: the box's hint and the Build button.
    private readonly string _buildGlyph, _placeholder;

    public UIElement Root { get; }
    public TextBox Input { get; }
    public TextBlock Error { get; }
    public Button Build { get; }
    /// <summary>Screenshots and files pasted or dropped on the box, for the agent.</summary>
    public AttachedFiles Files { get; }
    /// <summary>Ctrl+Enter or Build it, with something in the box (Self heal also with an empty box).</summary>
    public event Action? Submit;

    /// <summary>Self heal or Idea! when one is picked: the box then changes Crew's code instead of building a widget.</summary>
    public Crew.Core.AppChanges.AppChangeKind? Mode { get; private set; }

    private bool CanSend => Input.Text.Trim().Length > 0 || Files.Count > 0 || Mode == Crew.Core.AppChanges.AppChangeKind.Heal;

    public WidgetComposer(UIElement readyMade)
    {
        var p = Theme.Current;
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        var eyebrow = new TextBlock
        {
            Text = "WIDGETS",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 200,
            Foreground = Theme.B(p.AccentText),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var headline = new TextBlock
        {
            Text = "What should your next widget do?",
            FontSize = 34,
            FontWeight = FontWeights.Bold,
            Foreground = Theme.B(p.Text1),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        // "Describe it, talk it through with {agent ⌄}, then build it.": the agent that plans and builds (Settings →
        // Widget builder) named in the sentence; clicking it opens the same agent list as the ⌄ beside Plan.
        _agentName = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.AccentText), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 };
        var agentLink = Style(new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children = { _agentName, new FontIcon { Glyph = "\uE70D", FontSize = 10, Foreground = Theme.B(p.AccentText), VerticalAlignment = VerticalAlignment.Center } },
            },
            Padding = new Thickness(5, 1, 5, 1),
            MinHeight = 0,
            VerticalAlignment = VerticalAlignment.Center,
        }, ButtonKind.Text);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(agentLink, "Builder agent");
        BuilderAgents.Arrow(agentLink, ShowBuildLabel);
        TextBlock Words(string text) => new() { Text = text, FontSize = 15, Foreground = Theme.B(p.Text2), VerticalAlignment = VerticalAlignment.Center };
        var subline = new PullRequestsPage.WrapRow { Spacing = 2, LineSpacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
        subline.Children.Add(Words("Describe it, talk it through with"));
        subline.Children.Add(agentLink);
        subline.Children.Add(Words(", then build it."));

        // The prompt: no box of its own inside the rounded panel; 2 lines, growing to 6.
        Input = new TextBox
        {
            PlaceholderText = "A widget that shows which of my PRs are waiting on review, oldest first…",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 15,
            BorderThickness = new Thickness(0),
            Background = clear,
            Padding = new Thickness(4, 2, 4, 2),
            MinHeight = 2 * LineHeight + 8,
            MaxHeight = 6 * LineHeight + 8,
        };
        foreach (var key in new[] { "TextControlBackgroundFocused", "TextControlBackgroundPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushPointerOver", "TextControlBorderBrush" })
            Input.Resources[key] = clear;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(Input, "Describe the widget");
        ScrollViewer.SetVerticalScrollBarVisibility(Input, ScrollBarVisibility.Auto);
        Files = new AttachedFiles(message => { Error!.Text = message; Error.Visibility = Visibility.Visible; });
        Files.AcceptPaste(Input);
        Files.Changed += () => Build!.IsEnabled = CanSend;

        _addJira = Chip("+ Jira");
        _addAws = Chip("+ AWS logs");
        _selfHeal = Chip("Self heal", glyph: "\uE95E");
        _idea = Chip("Idea!", glyph: "\uE82F");
        _selfHeal.Click += (_, _) => SetMode(Mode == Crew.Core.AppChanges.AppChangeKind.Heal ? null : Crew.Core.AppChanges.AppChangeKind.Heal);
        _idea.Click += (_, _) => SetMode(Mode == Crew.Core.AppChanges.AppChangeKind.Idea ? null : Crew.Core.AppChanges.AppChangeKind.Idea);
        _addJira.Click += async (_, _) => await OpenJiraAsync();
        _addAws.Click += (_, _) => OpenAws();
        _jira.Changed += tag => Add(new Context(tag.StartsWith("issue:") ? tag[6..] : "Project " + tag[8..], tag.StartsWith("issue:")
            ? $"Jira issue {tag[6..]}: read it with crew.jira (GET /rest/api/3/issue/{tag[6..]})."
            : $"Jira project {tag[8..]}: search it with crew.jira (JQL project = {tag[8..]}).", null, Kind: "jira"));
        _aws.Changed += tag => { AwsPicked(tag, _awsForIdea); _awsForIdea = false; };
        ShowChips();

        var hint = new TextBlock { Text = "Ctrl + Enter", FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        Build = CrewButton("\uE945", "Build it", primary: true);
        Build.MinHeight = 40;
        Build.IsEnabled = false;
        _buildGlyph = Build.Content is StackPanel { Children: [FontIcon g, ..] } ? g.Glyph : "";
        _placeholder = Input.PlaceholderText;
        Build.Click += (_, _) => Send();
        // Plan, or Heal / Build with … for a change of Crew: the ⌄ beside it picks the agent that does the work
        // (BuilderAgents, the same list as Settings → Widget builder), remembered as that setting. A long name ends in "…".
        if (Build.Content is StackPanel { Children: [_, TextBlock buildText] })
        {
            buildText.TextTrimming = TextTrimming.CharacterEllipsis;
            Build.MaxWidth = 340;
        }
        var (buildRow, agentArrow) = SplitButton(Build, "Builder agent", primary: true);
        buildRow.VerticalAlignment = VerticalAlignment.Bottom;
        BuilderAgents.Arrow(agentArrow, ShowBuildLabel);
        var send = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Bottom, Children = { hint, buildRow } };
        var footer = new Grid { ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(_chips);
        footer.Children.Add(send);
        Grid.SetColumn(send, 1);

        var box = new Border
        {
            Background = Theme.B(p.Card),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(20),
            Padding = new Thickness(18, 16, 16, 14),
            Child = new StackPanel { Spacing = 14, Children = { Input, Files.Root, footer } },
        };
        ActionControls.AcceptImageDrops(box, files => Files.Add(files), message => { Error!.Text = message; Error.Visibility = Visibility.Visible; }, anyFile: true);
        // Focused: an accent border and a soft accent ring around the box.
        var glow = new Border { CornerRadius = new CornerRadius(24), Padding = new Thickness(4), Background = clear, Child = box };
        // layout: the box's sizes when they change (it drew shorter than its content: Build and the chips cut off).
        var lastLayout = "";
        box.LayoutUpdated += (_, _) =>
        {
            if (box.ActualHeight <= 0) return;
            var inner = (FrameworkElement)box.Child;
            var line = $"box {box.ActualHeight:0.#}/{box.DesiredSize.Height:0.#} inner {inner.ActualHeight:0.#}/{inner.DesiredSize.Height:0.#} " +
                $"input {Input.ActualHeight:0.#}/{Input.DesiredSize.Height:0.#} files {Files.Root.ActualHeight:0.#} " +
                $"footer {footer.ActualWidth:0.#}x{footer.ActualHeight:0.#}/{footer.DesiredSize.Height:0.#} rows {footer.RowDefinitions.Count} " +
                $"chips {_chips.ActualWidth:0.#}x{_chips.ActualHeight:0.#}/{_chips.DesiredSize.Height:0.#} send {send.ActualHeight:0.#}/{send.DesiredSize.Height:0.#} build {Build.ActualHeight:0.#}";
            if (line == lastLayout) return;
            lastLayout = line;
            Log.Write("layout: composer " + line);
        };
        Input.GotFocus += (_, _) => { box.BorderBrush = Theme.B(p.Accent); glow.Background = Theme.Soft(p.Accent); };
        Input.LostFocus += (_, _) => { box.BorderBrush = Theme.B(p.Border); glow.Background = clear; };
        Input.TextChanged += (_, _) => Build.IsEnabled = CanSend;
        Input.PreviewKeyDown += (_, e) =>
        {
            var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (e.Key == Windows.System.VirtualKey.Enter && ctrl) { e.Handled = true; Send(); }
        };

        // Narrow: Build it goes full width under the chips.
        footer.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 520;
            Grid.SetColumn(send, narrow ? 0 : 1);
            Grid.SetRow(send, narrow ? 1 : 0);
            if (narrow && footer.RowDefinitions.Count == 0)
            {
                footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                footer.RowSpacing = 12;
            }
            send.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            Build.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            buildRow.ColumnDefinitions[0].Width = narrow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            Build.MaxWidth = narrow ? double.PositiveInfinity : 340;
            if (narrow) { send.Orientation = Orientation.Vertical; } else send.Orientation = Orientation.Horizontal;
            Fit(e.NewSize.Width);
        };
        // The chips stay on one line beside Build: Ctrl + Enter shows only when there's room left for it.
        void Fit(double width)
        {
            if (width <= 0) return;
            var infinite = new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
            double chips = 0;
            var count = 0;
            foreach (var c in _chips.Children)
            {
                c.Measure(infinite);
                if (c.DesiredSize.Width <= 0) continue;
                chips += c.DesiredSize.Width;
                count++;
            }
            chips += Math.Max(0, count - 1) * _chips.Spacing;
            buildRow.Measure(infinite);
            if (hint.Visibility == Visibility.Visible) { hint.Measure(infinite); _hintWidth = Math.Max(_hintWidth, hint.DesiredSize.Width); }
            var room = width - footer.ColumnSpacing - chips - buildRow.DesiredSize.Width;
            hint.Visibility = width >= 520 && room >= _hintWidth + send.Spacing ? Visibility.Visible : Visibility.Collapsed;
        }
        _fitFooter = () => Fit(footer.ActualWidth);

        Error = new TextBlock
        {
            Foreground = Theme.B(Theme.TextOn(p.Critical)),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };

        // Examples put their full request in the box; they don't send it. Three chips, kept, whose words roll.
        // A background, so the gaps between the chips count as over the row (Hover doesn't see a leave there).
        var examples = new PullRequestsPage.WrapRow { Spacing = 8, LineSpacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Background = clear };
        _ideaOrder = [.. WidgetIdeas.All.OrderBy(_ => Random.Shared.Next())];
        for (var i = 0; i < Rolling; i++)
        {
            var slot = i;
            var chip = _ideaChips[slot] = Chip("", filled: true);
            var label = _ideaLabels[slot] = (TextBlock)chip.Content;
            label.RenderTransform = new TranslateTransform();
            // The label slides within its own box, clipped, so it leaves and enters inside the chip.
            chip.Content = null;
            var holder = new Grid { Children = { label } };
            holder.SizeChanged += (_, e) => holder.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(-2, -1, e.NewSize.Width + 4, e.NewSize.Height + 2) };
            chip.Content = holder;
            ShowIdea(slot, NextIdea());
            chip.Click += (_, _) =>
            {
                var idea = _ideas[slot];
                Input.Text = idea.Prompt;
                Input.Focus(FocusState.Programmatic);
                Input.SelectionStart = idea.Prompt.Length;
                UseIdeaChips(idea);
            };
            examples.Children.Add(chip);
        }
        // They stand still while the pointer is on them, a chip has focus, or the box is in use (see Roll).
        Hover(examples, () => _overIdeas = true, () => _overIdeas = false);
        examples.GotFocus += (_, _) => _ideaFocused = true;
        examples.LostFocus += (_, _) => _ideaFocused = false;
        _roll = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _roll.Interval = RollEvery;
        _roll.IsRepeating = true;
        _roll.Tick += (_, _) => Roll();

        Root = new StackPanel
        {
            MaxWidth = 820,
            Padding = new Thickness(24, 64, 24, 40),
            Spacing = 0,
            Children =
            {
                eyebrow,
                Gap(headline, 14),
                Gap(subline, 12),
                Gap(glow, 28),
                Gap(Error, 8),
                Gap(examples, 14),
                Gap((FrameworkElement)readyMade, 44),
            },
        };
        ((FrameworkElement)Root).Loaded += (_, _) =>
        {
            _roll.Start();
            ShowBuildLabel(); // Settings may have changed the builder agent
            _ = BuilderAgents.ModelsAsync(); // ready by the time the ⌄ is clicked
        };
        ((FrameworkElement)Root).Unloaded += (_, _) => StopRolling();
    }

    // ---- rolling example chips

    /// <summary>The next idea in the shuffled order that no chip shows.</summary>
    private WidgetIdeas.Idea NextIdea()
    {
        for (var tries = 0; tries < _ideaOrder.Count; tries++)
        {
            var idea = _ideaOrder[_nextIdea];
            _nextIdea = (_nextIdea + 1) % _ideaOrder.Count;
            if (!_ideas.Contains(idea)) return idea;
        }
        return _ideaOrder[0];
    }

    private void ShowIdea(int slot, WidgetIdeas.Idea idea)
    {
        _ideas[slot] = idea;
        _ideaLabels[slot].Text = idea.Label;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_ideaChips[slot], idea.Label);
    }

    /// <summary>
    /// A timer tick: the next chip in turn takes a new idea, unless the chips or the box are in use: the pointer on the
    /// chips, a chip focused, text in the box, or the box clicked or tabbed into. The page puts focus in the box itself
    /// when it opens (programmatic focus), and that doesn't stop the roll.
    /// </summary>
    private void Roll()
    {
        if (_overIdeas || _ideaFocused || Input.Text.Length > 0 || Input.FocusState is FocusState.Pointer or FocusState.Keyboard) return;
        var slot = _nextSlot;
        _nextSlot = (_nextSlot + 1) % Rolling;
        if (_ideaMoves[slot] is not null) return; // still moving
        var idea = NextIdea();
        var label = _ideaLabels[slot];
        // With Windows animations off, the words just change.
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled || label.XamlRoot is null) { ShowIdea(slot, idea); return; }
        // The old words slide up and fade out (quicker), the new ones rise from below and fade in.
        var leave = Move(label, 1, 0, 0, -10, 170, EasingMode.EaseIn);
        _ideaMoves[slot] = leave;
        leave.Completed += (_, _) =>
        {
            if (_ideaMoves[slot] != leave) return; // stopped meanwhile
            ShowIdea(slot, idea);
            var enter = Move(label, 0, 1, 10, 0, 260, EasingMode.EaseOut);
            _ideaMoves[slot] = enter;
            enter.Completed += (_, _) => { if (_ideaMoves[slot] == enter) _ideaMoves[slot] = null; };
            enter.Begin();
        };
        leave.Begin();
    }

    private static Storyboard Move(TextBlock label, double fromOpacity, double toOpacity, double fromY, double toY, int ms, EasingMode mode)
    {
        var duration = TimeSpan.FromMilliseconds(ms);
        var ease = new CubicEase { EasingMode = mode };
        var fade = new DoubleAnimation { From = fromOpacity, To = toOpacity, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(fade, label);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var slide = new DoubleAnimation { From = fromY, To = toY, Duration = duration, EasingFunction = ease };
        Storyboard.SetTarget(slide, label.RenderTransform);
        Storyboard.SetTargetProperty(slide, "Y");
        return new Storyboard { Children = { fade, slide } };
    }

    /// <summary>Off screen: no timer, and a chip caught mid-move is put back still, showing its idea.</summary>
    private void StopRolling()
    {
        _roll.Stop();
        for (var slot = 0; slot < Rolling; slot++)
        {
            if (_ideaMoves[slot] is not { } move) continue;
            _ideaMoves[slot] = null;
            move.Stop(); // back to full opacity, no offset
        }
    }

    /// <summary>The box's text with the chips' context, for the agent. Folders are given to the widget here.</summary>
    public string Request(Func<string, WidgetFolder> giveFolder)
    {
        var text = AttachedFiles.ForAgent(Input.Text.Trim(), Files.Files);
        if (_contexts.Count == 0) return text;
        var lines = _contexts.Select(c =>
        {
            if (c.Folder is not { } path) return "- " + c.Text;
            var f = giveFolder(path);
            return $"- A folder on this PC, already given to the widget: crew.folders() lists it as {f.Id} (\"{f.Name}\"). List its files with crew.listFiles.";
        });
        return text + "\n\nWhat this widget works with:\n" + string.Join("\n", lines);
    }

    /// <summary>Self heal's or Idea!'s request: the box's text, the attached files and what the chips added (Jira, folders).</summary>
    public string ChangeRequest()
    {
        var text = AttachedFiles.ForAgent(Input.Text.Trim(), Files.Files);
        var lines = _contexts.Where(c => !c.WidgetOnly).Select(c => "- " + (c.Folder is { } path ? "A folder on this PC: " + path : c.Text)).ToList();
        if (lines.Count == 0) return text;
        return (text.Length > 0 ? text + "\n\n" : "") + "About:\n" + string.Join("\n", lines);
    }

    /// <summary>After a build started: the box and its files empty, the chips go and the mode is off.</summary>
    public void Clear()
    {
        Input.Text = "";
        Files.Clear();
        _contexts.Clear();
        SetMode(null);
    }

    /// <summary>
    /// Picks Self heal, Idea! or neither (a widget). The page doesn't change: the picked chip lights, and the box's hint
    /// and the Build button's word follow.
    /// </summary>
    private void SetMode(Crew.Core.AppChanges.AppChangeKind? mode)
    {
        Mode = mode;
        var heal = mode == Crew.Core.AppChanges.AppChangeKind.Heal;
        Input.PlaceholderText = mode switch
        {
            null => _placeholder,
            _ when heal => "Optional: what's wrong. Empty: Claude reads Crew's log and fixes what it finds…",
            _ => "A feature for Crew: a button on each board card that copies the issue key…",
        };
        ShowBuildLabel();
        Build.IsEnabled = CanSend;
        PaintChip(_selfHeal, selected: heal);
        PaintChip(_idea, selected: mode == Crew.Core.AppChanges.AppChangeKind.Idea);
        Input.Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// The button's word for the mode: Plan for a widget (it starts the conversation; <see cref="WidgetPage"/> builds
    /// once Build is pressed there). Self heal and Idea! name the builder agent they run on: "Heal with
    /// claude-opus-5-5", just "Heal" / "Build" on Relay's default.
    /// </summary>
    private void ShowBuildLabel()
    {
        var heal = Mode == Crew.Core.AppChanges.AppChangeKind.Heal;
        var setting = Services.AppHost.Instance.Settings.WidgetBuilder;
        var agent = BuilderAgents.Name(setting);
        _agentName.Text = BuilderAgents.Label(setting);
        _fitFooter();
        if (Mode is null) { Relabel(Build, "\uE8BD", "Plan"); return; }
        var word = heal ? "Heal" : "Build";
        Relabel(Build, Mode is null ? _buildGlyph : heal ? "\uE95E" : "\uE82F", agent is null ? word : $"{word} with {agent}");
    }

    public void Focus() => Input.Focus(FocusState.Programmatic);

    private void Send()
    {
        if (!CanSend) return;
        Submit?.Invoke();
    }

    // ---- context chips

    private async Task OpenJiraAsync()
    {
        var host = AppHost.Instance;
        var projects = host.Settings.ProjectKeys.Select(k => new SearchPicker.Choice("project:" + k, k, "Projects")).ToList();
        _jira.Set(projects, "");
        _jira.OpenAt(_addJira);
        if (_issuesLoaded) return;
        // Your open issues come after the projects, read once (the list re-opens with them).
        try
        {
            var mine = await Task.Run(() => host.Jira.SearchAsync("assignee = currentUser() AND statusCategory != Done ORDER BY updated DESC", CancellationToken.None, 50));
            _issuesLoaded = true;
            _jira.Set([.. projects, .. mine.Select(i => new SearchPicker.Choice("issue:" + i.Key, $"{i.Key} {i.Summary}", "My open issues", i.Status))], "");
        }
        catch (Exception ex) { Log.Write($"widget builder: my issues: {ex.Message}"); }
    }

    /// <summary>
    /// An example picked: the chips its request needs come on (AWS logs: Connect's only log group straight away, the list
    /// to pick from when there are several; a folder: the folder picker), and chips an earlier example turned on that this
    /// one doesn't need go. Chips added by hand stay.
    /// </summary>
    private async void UseIdeaChips(WidgetIdeas.Idea idea)
    {
        try
        {
            if (_contexts.RemoveAll(c => c.FromIdea && !(c.Kind == "aws" && idea.NeedsAws || c.Kind == "folder" && idea.NeedsFolder)) > 0) ShowChips();
            if (idea.NeedsAws && !_contexts.Any(c => c.Kind == "aws"))
            {
                var groups = ConnectProfiles().ToList();
                if (groups.Count > 1) { OpenAws(forIdea: true); return; }
                AwsPicked(groups.Count == 1 ? $"aws:{groups[0].Region}|{groups[0].Group}|{groups[0].Env}" : "aws:any", fromIdea: true);
            }
            if (idea.NeedsFolder && !_contexts.Any(c => c.Kind == "folder")) await PickFolderAsync(fromIdea: true);
        }
        catch (Exception ex) { Log.Write($"widget builder: example chips: {ex.Message}"); }
    }

    /// <summary>Connect's log groups (environment, region, group), never its keys: the widget asks for its own.</summary>
    private void OpenAws(bool forIdea = false)
    {
        _awsForIdea = forIdea;
        var choices = new List<SearchPicker.Choice>();
        foreach (var (env, region, group) in ConnectProfiles())
            choices.Add(new SearchPicker.Choice($"aws:{region}|{group}|{env}", env.Length > 0 ? $"{env} · {group}" : group, "Connect's log groups", region));
        choices.Add(new SearchPicker.Choice("aws:any", "Any log group (the widget asks)", "Other"));
        _aws.Set(choices, "");
        _aws.OpenAt(_addAws);
    }

    private void AwsPicked(string tag, bool fromIdea = false)
    {
        const string how = "Sign AWS requests the way the Connect widget does (copy its aws.js from Crew's widget gallery folder, " +
                           "WidgetGallery\\connect next to Crew.App.exe) and ask the user for an AWS access key in the widget's own settings, " +
                           "kept with crew.storage: never put a key in the code.";
        if (tag == "aws:any") { Add(new Context("AWS logs", "AWS CloudWatch logs; the user picks the log group. " + how, WidgetOnly: true, Kind: "aws", FromIdea: fromIdea)); return; }
        var parts = tag[4..].Split('|');
        var (region, group, env) = (parts[0], parts[1], parts.Length > 2 ? parts[2] : "");
        Add(new Context(env.Length > 0 ? $"AWS · {env}" : "AWS logs", $"AWS CloudWatch logs: log group {group} in {region}{(env.Length > 0 ? $" ({env})" : "")}. " + how,
            WidgetOnly: true, Kind: "aws", FromIdea: fromIdea));
    }

    private static IEnumerable<(string Env, string Region, string Group)> ConnectProfiles()
    {
        var store = WidgetHost.Instance.Store;
        var gallery = Gallery.List(Path.Combine(AppContext.BaseDirectory, "WidgetGallery")).FirstOrDefault(i => i.Slug == "connect");
        if (gallery is null || store.Installed(gallery) is not { } connect) yield break;
        if (store.DataGet(connect.Id, "connect") is not { } data || !data.TryGetProperty("profiles", out var profiles) || profiles.ValueKind != System.Text.Json.JsonValueKind.Array) yield break;
        foreach (var pr in profiles.EnumerateArray())
        {
            string S(string n) => pr.TryGetProperty(n, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : "";
            if (S("group").Length > 0) yield return (S("env"), S("region"), S("group"));
        }
    }

    private async Task PickFolderAsync(bool fromIdea = false)
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
        if (await picker.PickSingleFolderAsync() is not { } folder) return;
        Add(new Context("Folder · " + folder.Name, "", folder.Path, Kind: "folder", FromIdea: fromIdea));
    }

    private void Add(Context c)
    {
        if (_contexts.Any(x => x.Label == c.Label && x.Folder == c.Folder)) return;
        _contexts.Add(c);
        ShowChips();
        Input.Focus(FocusState.Programmatic);
    }

    /// <summary>The added contexts (filled, with ×), the + chips, then Self heal and Idea!.</summary>
    private void ShowChips()
    {
        _chips.Children.Clear();
        foreach (var c in _contexts)
        {
            var chip = Chip(c.Label + "  ×", filled: true, accent: true);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, "Remove " + c.Label);
            chip.Click += (_, _) => { _contexts.Remove(c); ShowChips(); };
            _chips.Children.Add(chip);
        }
        _chips.Children.Add(_addJira);
        _chips.Children.Add(_addAws);
        _chips.Children.Add(_selfHeal);
        _chips.Children.Add(_idea);
        _fitFooter();
    }

    /// <summary>
    /// A round chip: outlined (+ Jira), filled (an example), or accent-filled (an added context, a picked mode); with
    /// <paramref name="glyph"/> an icon before the text (Self heal, Idea!).
    /// </summary>
    private static Button Chip(string text, bool filled = false, bool accent = false, string? glyph = null)
    {
        var label = new TextBlock { Text = text, FontSize = 13 };
        var b = new Button
        {
            Content = glyph is null ? label : new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { new FontIcon { Glyph = glyph, FontSize = 13 }, label },
            },
            Padding = new Thickness(14, 6, 14, 7),
            MinHeight = 0,
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
        };
        PaintChip(b, filled, accent);
        return b;
    }

    /// <summary>A mode chip (Self heal, Idea!): accent-filled while picked, outlined otherwise.</summary>
    private static void PaintChip(Button b, bool selected) => PaintChip(b, filled: false, accent: selected);

    private static void PaintChip(Button b, bool filled, bool accent)
    {
        var p = Theme.Current;
        var bg = accent ? Theme.Soft(p.Accent) : filled ? Theme.B(p.Card2) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var hover = accent ? Theme.B(p.Accent, 0x55) : Theme.B(p.Card2);
        var fg = Theme.B(accent ? p.AccentText : p.Text1);
        var border = accent || filled ? bg : Theme.B(p.Border);
        Paint(b, bg, hover, hover, fg, fg, border, accent ? Theme.B(p.Accent) : Theme.B(p.Text3));
    }

    private static FrameworkElement Gap(FrameworkElement e, double top)
    {
        e.Margin = new Thickness(e.Margin.Left, top, e.Margin.Right, e.Margin.Bottom);
        return e;
    }
}
