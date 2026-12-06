using Crew.App.Services;
using Crew.Core.Widgets;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The widget builder's start ("What should your next widget do?"): a prompt box that grows from 2 to 6 lines, context
/// chips that say what the widget works with (+ Jira: a project or issue, + AWS logs: one of Connect's log groups,
/// + Local folder: a folder given to the widget), Ctrl+Enter or Build it, and example requests that fill the box
/// (they don't send it). <see cref="WidgetPage"/> runs the request as an agent round, as before.
/// Self heal and Idea! switch the box from a widget to a change of Crew's own code (<see cref="AppChanges"/>): Self heal
/// reads Crew's log and fixes what it shows (the box is optional: extra instructions or a problem to fix), Idea! builds
/// the feature the box describes. In either, the widget-only chips, examples and ready-made widgets hide.
/// </summary>
internal sealed class WidgetComposer
{
    /// <summary>What a chip added: its label on the chip, and the line the agent reads.</summary>
    /// <param name="WidgetOnly">Only for a widget (AWS logs): dropped when Self heal or Idea! is picked, as folders are.</param>
    private sealed record Context(string Label, string Text, string? Folder = null, bool WidgetOnly = false);

    private static readonly string[] Examples = ["Stand-up timer for the team", "Show failed ECS deploys", "Pomodoro linked to my ticket"];
    private const double LineHeight = 22;

    private readonly List<Context> _contexts = [];
    private readonly PullRequestsPage.WrapRow _chips = new() { Spacing = 8, LineSpacing = 8 };
    private readonly Button _addJira, _addAws, _addFolder, _selfHeal, _idea;
    private readonly SearchPicker _jira = new("", "Find a project or issue") { Command = true };
    private readonly SearchPicker _aws = new("", "Find a log group") { Command = true };
    private bool _issuesLoaded;

    // What a mode changes: the heading, the hint, the placeholder, the Build button, and what hides.
    private readonly TextBlock _eyebrow, _headline, _subline;
    private readonly FrameworkElement _examples, _readyMade;
    private readonly string _buildGlyph, _placeholder;

    public UIElement Root { get; }
    public TextBox Input { get; }
    public TextBlock Error { get; }
    public Button Build { get; }
    /// <summary>Ctrl+Enter or Build it, with something in the box (Self heal also with an empty box).</summary>
    public event Action? Submit;

    /// <summary>Self heal or Idea! when one is picked: the box then changes Crew's code instead of building a widget.</summary>
    public Crew.Core.AppChanges.AppChangeKind? Mode { get; private set; }

    private bool CanSend => Input.Text.Trim().Length > 0 || Mode == Crew.Core.AppChanges.AppChangeKind.Heal;

    public WidgetComposer(UIElement readyMade)
    {
        var p = Theme.Current;
        var clear = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        var eyebrow = _eyebrow = new TextBlock
        {
            Text = "WIDGETS",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 200,
            Foreground = Theme.B(p.AccentText),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var headline = _headline = new TextBlock
        {
            Text = "What should your next widget do?",
            FontSize = 34,
            FontWeight = FontWeights.Bold,
            Foreground = Theme.B(p.Text1),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var subline = _subline = new TextBlock
        {
            Text = "Describe it in a sentence. Claude builds it, you try it, then keep it.",
            FontSize = 15,
            Foreground = Theme.B(p.Text2),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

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

        _addJira = Chip("+ Jira");
        _addAws = Chip("+ AWS logs");
        _addFolder = Chip("+ Local folder");
        _selfHeal = Chip("Self heal", glyph: "\uE95E");
        _idea = Chip("Idea!", glyph: "\uE82F");
        _selfHeal.Click += (_, _) => SetMode(Mode == Crew.Core.AppChanges.AppChangeKind.Heal ? null : Crew.Core.AppChanges.AppChangeKind.Heal);
        _idea.Click += (_, _) => SetMode(Mode == Crew.Core.AppChanges.AppChangeKind.Idea ? null : Crew.Core.AppChanges.AppChangeKind.Idea);
        _addJira.Click += async (_, _) => await OpenJiraAsync();
        _addAws.Click += (_, _) => OpenAws();
        _addFolder.Click += async (_, _) => await PickFolderAsync();
        _jira.Changed += tag => Add(new Context(tag.StartsWith("issue:") ? tag[6..] : "Project " + tag[8..], tag.StartsWith("issue:")
            ? $"Jira issue {tag[6..]}: read it with crew.jira (GET /rest/api/3/issue/{tag[6..]})."
            : $"Jira project {tag[8..]}: search it with crew.jira (JQL project = {tag[8..]}).", null));
        _aws.Changed += tag => AwsPicked(tag);
        ShowChips();

        var hint = new TextBlock { Text = "Ctrl + Enter", FontSize = 12, Foreground = Theme.B(p.Text3), VerticalAlignment = VerticalAlignment.Center };
        Build = CrewButton("", "Build it", primary: true);
        Build.MinHeight = 40;
        Build.IsEnabled = false;
        _buildGlyph = Build.Content is StackPanel { Children: [FontIcon g, ..] } ? g.Glyph : "";
        _placeholder = Input.PlaceholderText;
        Build.Click += (_, _) => Send();
        var send = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Bottom, Children = { hint, Build } };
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
            Child = new StackPanel { Spacing = 14, Children = { Input, footer } },
        };
        // Focused: an accent border and a soft accent ring around the box.
        var glow = new Border { CornerRadius = new CornerRadius(24), Padding = new Thickness(4), Background = clear, Child = box };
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
            hint.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            if (narrow) { send.Orientation = Orientation.Vertical; } else send.Orientation = Orientation.Horizontal;
        };

        Error = new TextBlock
        {
            Foreground = Theme.B(Theme.TextOn(p.Critical)),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };

        // Examples fill the box; they don't send it.
        var examples = new PullRequestsPage.WrapRow { Spacing = 8, LineSpacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var text in Examples)
        {
            var chip = Chip(text, filled: true);
            chip.Click += (_, _) => { Input.Text = text; Input.Focus(FocusState.Programmatic); Input.SelectionStart = text.Length; };
            examples.Children.Add(chip);
        }
        _examples = examples;
        _readyMade = (FrameworkElement)readyMade;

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
    }

    /// <summary>The box's text with the chips' context, for the agent. Folders are given to the widget here.</summary>
    public string Request(Func<string, WidgetFolder> giveFolder)
    {
        var text = Input.Text.Trim();
        if (_contexts.Count == 0) return text;
        var lines = _contexts.Select(c =>
        {
            if (c.Folder is not { } path) return "- " + c.Text;
            var f = giveFolder(path);
            return $"- A folder on this PC, already given to the widget: crew.folders() lists it as {f.Id} (\"{f.Name}\"). List its files with crew.listFiles.";
        });
        return text + "\n\nWhat this widget works with:\n" + string.Join("\n", lines);
    }

    /// <summary>Self heal's or Idea!'s request: the box's text with the Jira context the chips added.</summary>
    public string ChangeRequest()
    {
        var text = Input.Text.Trim();
        var lines = _contexts.Where(c => !c.WidgetOnly && c.Folder is null).Select(c => "- " + c.Text).ToList();
        if (lines.Count == 0) return text;
        return (text.Length > 0 ? text + "\n\n" : "") + "About:\n" + string.Join("\n", lines);
    }

    /// <summary>After a build started: the box empties, the chips go and the mode is off.</summary>
    public void Clear()
    {
        Input.Text = "";
        _contexts.Clear();
        SetMode(null);
    }

    /// <summary>Picks Self heal, Idea! or neither (a widget): the words, the Build button and what shows follow.</summary>
    private void SetMode(Crew.Core.AppChanges.AppChangeKind? mode)
    {
        Mode = mode;
        var heal = mode == Crew.Core.AppChanges.AppChangeKind.Heal;
        if (mode is not null) _contexts.RemoveAll(c => c.WidgetOnly || c.Folder is not null);
        (_eyebrow.Text, _headline.Text, _subline.Text, Input.PlaceholderText) = mode switch
        {
            null => ("WIDGETS", "What should your next widget do?", "Describe it in a sentence. Claude builds it, you try it, then keep it.", _placeholder),
            _ when heal => ("SELF HEAL", "What should Crew heal?",
                "Leave it empty: Claude reads Crew's log and fixes what it finds. Or name a problem. You restart, try it, then it opens a pull request.",
                "Optional: the summary field stops at 10 characters…"),
            _ => ("IDEA!", "What should Crew do next?",
                "Describe a feature. Claude builds it into Crew, you restart and try it, then it opens a pull request.",
                "A button on each board card that copies the issue key…"),
        };
        Relabel(Build, mode is null ? _buildGlyph : heal ? "\uE95E" : "\uE82F", mode is null ? "Build it" : heal ? "Heal" : "Build");
        Build.IsEnabled = CanSend;
        _examples.Visibility = _readyMade.Visibility = mode is null ? Visibility.Visible : Visibility.Collapsed;
        PaintChip(_selfHeal, selected: heal);
        PaintChip(_idea, selected: mode == Crew.Core.AppChanges.AppChangeKind.Idea);
        ShowChips();
        Input.Focus(FocusState.Programmatic);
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

    /// <summary>Connect's log groups (environment, region, group), never its keys: the widget asks for its own.</summary>
    private void OpenAws()
    {
        var choices = new List<SearchPicker.Choice>();
        foreach (var (env, region, group) in ConnectProfiles())
            choices.Add(new SearchPicker.Choice($"aws:{region}|{group}|{env}", env.Length > 0 ? $"{env} · {group}" : group, "Connect's log groups", region));
        choices.Add(new SearchPicker.Choice("aws:any", "Any log group (the widget asks)", "Other"));
        _aws.Set(choices, "");
        _aws.OpenAt(_addAws);
    }

    private void AwsPicked(string tag)
    {
        const string how = "Sign AWS requests the way the Connect widget does (copy its aws.js from Crew's widget gallery folder, " +
                           "WidgetGallery\\connect next to Crew.App.exe) and ask the user for an AWS access key in the widget's own settings, " +
                           "kept with crew.storage: never put a key in the code.";
        if (tag == "aws:any") { Add(new Context("AWS logs", "AWS CloudWatch logs; the user picks the log group. " + how, WidgetOnly: true)); return; }
        var parts = tag[4..].Split('|');
        var (region, group, env) = (parts[0], parts[1], parts.Length > 2 ? parts[2] : "");
        Add(new Context(env.Length > 0 ? $"AWS · {env}" : "AWS logs", $"AWS CloudWatch logs: log group {group} in {region}{(env.Length > 0 ? $" ({env})" : "")}. " + how, WidgetOnly: true));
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

    private async Task PickFolderAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
        if (await picker.PickSingleFolderAsync() is not { } folder) return;
        Add(new Context("Folder · " + folder.Name, "", folder.Path));
    }

    private void Add(Context c)
    {
        if (_contexts.Any(x => x.Label == c.Label && x.Folder == c.Folder)) return;
        _contexts.Add(c);
        ShowChips();
        Input.Focus(FocusState.Programmatic);
    }

    /// <summary>The added contexts (filled, with ×), the + chips (only + Jira in Self heal or Idea!), then Self heal and Idea!.</summary>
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
        if (Mode is null)
        {
            _chips.Children.Add(_addAws);
            _chips.Children.Add(_addFolder);
        }
        _chips.Children.Add(_selfHeal);
        _chips.Children.Add(_idea);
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
