using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Shapes;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The Teams time clock in the top bar, two chips: the team ("6 in · 2 break" behind the first faces, rings coloured by
/// state) and the user's own clock ("In · 2m" in green, "Break · 3m" in amber, "Clock in" while out). Either chip opens
/// one panel: the user's own actions on top (Time off and Clock in, or Start/End break and Clock out), then who on the team is in,
/// on a break or out today. Always shown: before a Microsoft account is connected, a click opens the sign-in window
/// and saves the account and team, so it's asked once (Windows keeps the sign-in after that).
/// </summary>
public sealed class ClockButton
{
    private const string GlyphIn = "", GlyphBreak = "", GlyphOut = "", GlyphTimeOff = "";

    private readonly StackPanel _root = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _teamChip = Chip();
    private readonly StackPanel _faces = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _teamLabel = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
    private readonly Border _myChip = Chip();
    private readonly Ellipse _myDot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _myLabel = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
    private readonly TeamsClock _clock = TeamsClock.Instance;
    private bool _showAllOut;
    private TimeOffForm? _timeOff; // the time off request, while the panel shows it

    // Maximized: the presence strip under the title (state chips, then everyone's face and name).
    private readonly Border _strip = new()
    {
        CornerRadius = new CornerRadius(12),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(16, 12, 12, 14),
        Margin = new Thickness(24, 0, 24, 8),
    };
    private ClockState? _stripFilter; // a clicked state chip shows only those people

    private static bool Minimized => AppHost.Instance.Settings.TeamsStripMinimized;

    /// <summary>Maximized ⇄ minimized, remembered in settings.</summary>
    private void SetMinimized(bool minimized)
    {
        AppHost.Instance.Settings.TeamsStripMinimized = minimized;
        var store = AppHost.Instance.SettingsStore;
        var saved = store.Load();
        saved.TeamsStripMinimized = minimized;
        store.Save(saved);
        _flyout.Hide();
        Render();
    }

    /// <summary>
    /// The attendance bell, in the clock panel and on the team strip: on, a notification each time a teammate clocks
    /// in, takes a break or clocks out (Crew reads the team every few minutes); off, a crossed-out bell.
    /// </summary>
    private Button Bell(double size)
    {
        var t = Theme.Current;
        var on = AppHost.Instance.Settings.TeamClockAlerts;
        var b = new Button
        {
            Content = new FontIcon { Glyph = on ? "\uEA8F" : "\uE7ED", FontSize = size, Foreground = Theme.B(on ? t.AccentText : t.Text3) },
            Padding = new Thickness(8, 6, 8, 6),
            Background = Theme.B(t.Card, 0),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, on ? "Team alerts on" : "Team alerts off");
        b.Click += (_, _) => SetAlerts(!on);
        return b;
    }

    private void SetAlerts(bool on)
    {
        AppHost.Instance.Settings.TeamClockAlerts = on;
        var store = AppHost.Instance.SettingsStore;
        var saved = store.Load();
        saved.TeamClockAlerts = on;
        store.Save(saved);
        Toast(_root, on ? "Team alerts on: you'll hear when someone clocks in, takes a break or clocks out" : "Team alerts off");
        Render();
        if (_flyout.IsOpen) _flyout.Content = Panel();
    }

    public ClockButton()
    {
        _teamChip.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _faces, _teamLabel } };
        _teamChip.Padding = new Thickness(6, 4, 12, 4);
        _myChip.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _myDot, _myLabel } };
        _myChip.Padding = new Thickness(12, 6, 14, 6);
        Clickable(_teamChip, Open);
        Clickable(_myChip, Open);
        _root.Children.Add(_teamChip);
        _root.Children.Add(_myChip);

        _flyout.FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter)) { BasedOn = FlyoutBase() };
        _flyout.Closed += (_, _) => { _showAllOut = false; _timeOff = null; };
        Action changed = () => _root.DispatcherQueue.TryEnqueue(() =>
        {
            Render();
            if (_flyout.IsOpen) _flyout.Content = Panel();
        });
        Action reloaded = () => _root.DispatcherQueue.TryEnqueue(() => { Render(); _ = _clock.RefreshAsync(); });
        _clock.Changed += changed;
        AppHost.Instance.SettingsReloaded += reloaded;
        // The minutes count on while the window is open.
        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        tick.Tick += (_, _) => Render();
        tick.Start();
        _unhook = () => { _clock.Changed -= changed; AppHost.Instance.SettingsReloaded -= reloaded; tick.Stop(); };
        Render();
    }

    private readonly Action _unhook;

    /// <summary>Stops listening and ticking: the window that owns the clock closed (a theme change makes a new one).</summary>
    public void Unhook() => _unhook();

    public FrameworkElement Root => _root;
    /// <summary>The presence strip, placed directly under the Crew title (shown while maximized).</summary>
    public FrameworkElement Strip => _strip;

    private static string Span(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {Math.Max(0, t.Minutes):00}m" : $"{Math.Max(0, (int)t.TotalMinutes)}m";

    private static Border Chip() => new()
    {
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A chip that reacts to the pointer and clicks (its colours change with the clock, so not Pressable).</summary>
    private static void Clickable(Border chip, Action onClick)
    {
        var down = false;
        chip.PointerEntered += (_, _) => chip.Opacity = 0.85;
        chip.PointerExited += (_, _) => { chip.Opacity = 1; down = false; };
        chip.PointerPressed += (_, e) => { if (e.GetCurrentPoint(chip).Properties.IsLeftButtonPressed) { down = true; chip.Opacity = 0.7; } };
        chip.PointerReleased += (_, _) => { chip.Opacity = 0.85; if (down) AfterPointerEvent(onClick); down = false; };
    }

    private void Open()
    {
        // Not connected yet: sign in right here, saved at once; with several teams, ask which.
        if (!TeamsClock.Configured)
        {
            _ = ConnectAsync();
            return;
        }
        // Signed out of Microsoft: the sign-in window straight away, then the clock-in the click was for.
        if (_clock.NeedsSignIn)
        {
            _ = _clock.SignInAgainAsync(thenClockIn: true);
            return;
        }
        _flyout.Content = Panel();
        _flyout.ShowAt(_myChip);
        _ = _clock.RefreshAsync(); // fresh faces while the panel is open; it redraws when Teams answers
    }

    private async Task ConnectAsync()
    {
        var teams = await _clock.ConnectAsync();
        if (TeamsClock.Configured || teams.Count < 2) return;
        var picker = new SearchPicker("\uE716", "Search your teams") { Placeholder = "Pick your team" };
        picker.Set(teams.Select(t => new SearchPicker.Choice(t.Id, t.Name)).ToList(), "");
        picker.Changed += id =>
        {
            if (teams.FirstOrDefault(t => t.Id == id) is not { } team) return;
            _clock.ChooseTeam(team);
            _flyout.Hide();
        };
        _flyout.Content = new StackPanel
        {
            Spacing = 10,
            Width = 320,
            Children =
            {
                new TextBlock { Text = "Which team?", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.Text1) },
                new TextBlock { Text = $"Signed in as {AppHost.Instance.Settings.TeamsAccount}. Pick the team whose Shifts schedule you clock into.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Theme.B(Theme.Current.Text2) },
                picker.Root,
            },
        };
        _flyout.ShowAt(_myChip);
    }

    private static string StateColor(ClockState s) => s switch
    {
        ClockState.In => Theme.Current.Success,
        ClockState.Break => Theme.Current.Warning,
        _ => Theme.Current.Text3,
    };

    private void Render()
    {
        var t = Theme.Current;
        _root.Visibility = Visibility.Visible;
        // Connected but Teams hasn't answered yet: "Clock in" could be wrong (already in), so say it's checking.
        var checking = TeamsClock.Configured && !_clock.Known && _clock.Error is null;

        // Own chip.
        var now = DateTimeOffset.Now;
        string color;
        if (_clock.Card is { OnBreak: true } onBreak)
        {
            _myLabel.Text = "Break · " + Span(now - (onBreak.BreakSince ?? now));
            color = t.Warning;
        }
        else if (_clock.Card is { } card)
        {
            _myLabel.Text = (card.Place ?? "Online") + " · " + Span(now - card.ClockedInAt);
            color = t.Success;
        }
        else
        {
            _myLabel.Text = _clock.Busy ? "Signing in…" : checking ? "Checking…" : "Clock in";
            color = _clock.Error is not null ? t.Critical : t.Text3;
        }
        var active = _clock.Card is not null;
        _myChip.Background = active ? Theme.Soft(color) : Theme.B(t.Card2);
        _myChip.BorderBrush = active ? Theme.B(color, 0x66) : Theme.B(t.Border);
        _myLabel.Foreground = Theme.B(active ? color : t.Text1);
        _myDot.Fill = active ? Theme.B(color) : null;
        _myDot.Stroke = active ? null : Theme.B(color);
        _myDot.StrokeThickness = active ? 0 : 1.5;
        _myChip.Opacity = _clock.Busy || checking ? 0.6 : 1;

        // Team chip: the first faces of who's in or on a break, and the counts.
        var team = _clock.Team;
        var ins = team.Count(p => p.State == ClockState.In);
        var breaks = team.Count(p => p.State == ClockState.Break);
        _teamChip.Visibility = Minimized && ins + breaks > 0 ? Visibility.Visible : Visibility.Collapsed;
        RenderStrip();
        _teamChip.Background = Theme.B(t.Card2);
        _teamChip.BorderBrush = Theme.B(t.Border);
        _teamLabel.Foreground = Theme.B(t.Text1);
        _teamLabel.Text = $"{ins} online" + (breaks > 0 ? $" · {breaks} on break" : "");
        _faces.Children.Clear();
        foreach (var p in team.Where(p => p.State != ClockState.Out).Take(3))
            _faces.Children.Add(Face(p, _faces.Children.Count == 0));
    }

    /// <summary>The maximized strip: state chips (click one to show only those people), minimize, then the faces.</summary>
    private void RenderStrip()
    {
        var t = Theme.Current;
        var team = _clock.Team;
        var show = _root.Visibility == Visibility.Visible && !Minimized && team.Count > 0;
        _strip.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        _strip.Background = Theme.B(t.Card);
        _strip.BorderBrush = Theme.B(t.Border);

        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        chips.Children.Add(StateChip(null, $"All {team.Count}"));
        foreach (var (state, label) in new[] { (ClockState.In, "online"), (ClockState.Break, "on break"), (ClockState.Out, "offline") })
        {
            var count = team.Count(p => p.State == state);
            if (count == 0) continue;
            chips.Children.Add(StateChip(state, $"{count} {label}"));
        }

        var minimize = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 13 }, // BackToWindow
            Padding = new Thickness(8, 6, 8, 6),
            Background = Theme.B(t.Card, 0),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        minimize.Click += (_, _) => SetMinimized(true);
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var bell = Bell(13);
        Grid.SetColumn(bell, 1);
        Grid.SetColumn(minimize, 2);
        top.Children.Add(chips);
        top.Children.Add(bell);
        top.Children.Add(minimize);

        var faces = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 84, Margin = new Thickness(0, 12, 0, 0) };
        var names = ShortNames(team);
        foreach (var p in team.Where(p => _stripFilter is null || p.State == _stripFilter))
            faces.Children.Add(Person(p, names[p.UserId]));

        _strip.Child = new StackPanel { Children = { top, faces } };
    }

    /// <summary>"6 online" in the state's colour; clicked, the strip shows only those people ("All": everyone).</summary>
    private Border StateChip(ClockState? state, string label)
    {
        var t = Theme.Current;
        var color = state is { } st ? StateColor(st) : t.Text1;
        var on = _stripFilter == state;
        var neutral = state is null or ClockState.Out;
        FrameworkElement marker = state switch
        {
            null => new FontIcon { Glyph = "", FontSize = 12, Foreground = Theme.B(t.Text2) }, // People
            ClockState.Break => new FontIcon { Glyph = GlyphBreak, FontSize = 11, Foreground = Theme.B(color) },
            ClockState.In => new Ellipse { Width = 9, Height = 9, Fill = Theme.B(color) },
            _ => new Ellipse { Width = 9, Height = 9, Stroke = Theme.B(t.Text2), StrokeThickness = 1.5 },
        };
        marker.VerticalAlignment = VerticalAlignment.Center;
        var chip = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(on ? 2 : 1),
            Padding = new Thickness(12, 4, 14, 4),
            Background = neutral ? Theme.B(t.Card2) : Theme.Soft(color),
            BorderBrush = neutral ? Theme.B(on ? t.Text2 : t.Border) : Theme.B(color, on ? (byte)0xFF : (byte)0x55),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    marker,
                    new TextBlock { Text = label, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Theme.B(neutral ? t.Text2 : color) },
                },
            },
        };
        Clickable(chip, () => { _stripFilter = state; RenderStrip(); });
        return chip;
    }

    /// <summary>A face in the strip: ringed initials, then the short name (with the minutes when on a break).</summary>
    private static StackPanel Person(TeamClock p, string name)
    {
        var t = Theme.Current;
        var color = StateColor(p.State);
        var label = p.State == ClockState.Break ? $"{name} {Span(DateTimeOffset.Now - p.Since)}" : name;
        var face = new Grid
        {
            Width = 46,
            Height = 46,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new Border
                {
                    CornerRadius = new CornerRadius(23),
                    BorderThickness = new Thickness(p.State == ClockState.Out ? 1.5 : 3),
                    BorderBrush = Theme.B(p.State == ClockState.Out ? t.Border : color),
                    Child = Avatar(p.Name, p.State == ClockState.Out ? 43 : 40),
                },
            },
        };
        // Where they clocked in (the note Crew writes): only while they're in or on a break.
        if (p.State != ClockState.Out && p.Place is { } place) face.Children.Add(PlaceBadge(place));
        return new StackPanel
        {
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = p.State == ClockState.Out ? 0.65 : 1,
            Children =
            {
                face,
                new TextBlock
                {
                    Text = label,
                    FontSize = 12.5,
                    MaxWidth = 80,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = Theme.B(p.State switch { ClockState.Break => t.Warning, ClockState.Out => t.Text3, _ => t.Text1 }),
                },
            },
        };
    }

    /// <summary>Clock in's chevron: Office or Remote, remembered; the next clock-in's time card gets it as its note.</summary>
    private MenuFlyout PlaceMenu()
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        foreach (var place in ClockPlace.All)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = place,
                GroupName = "clock-place",
                IsChecked = place == _clock.Place,
                Icon = new FontIcon { Glyph = Glyphs.ClockPlace(place) },
            };
            item.Click += (_, _) => _clock.SetPlace(place); // Changed redraws the open panel with its label
            menu.Items.Add(item);
        }
        AddWidgetItems(menu);
        return menu;
    }

    /// <summary>Widgets' own clock buttons (crew.buttons, place "clock") in a chevron menu, after a line.</summary>
    private void AddWidgetItems(MenuFlyout menu)
    {
        var buttons = WidgetHost.Instance.Buttons(Crew.Core.Widgets.ButtonPlaces.Clock);
        if (buttons.Count == 0) return;
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var (view, button) in buttons)
        {
            var item = new MenuFlyoutItem { Text = button.Label.Length > 0 ? button.Label : button.Id, Icon = WidgetButtonRow.MenuIconOf(button) };
            item.Click += (_, _) => view.ClickButton(button, ClockPayload());
            menu.Items.Add(item);
        }
    }

    /// <summary>What a clock button's click tells its widget: the clock now, the place, and since when.</summary>
    private Crew.Core.Widgets.ClockClick ClockPayload() => _clock.Card switch
    {
        { OnBreak: true } c => new("break", c.Place?.ToLowerInvariant(), c.BreakSince ?? c.ClockedInAt),
        { } c => new("in", c.Place?.ToLowerInvariant(), c.ClockedInAt),
        null => new("out", _clock.Place.ToLowerInvariant(), null),
    };

    /// <summary>Where a teammate clocked in, on their face's top right: a house (remote) or a briefcase (office).</summary>
    private static Border PlaceBadge(string place)
    {
        var t = Theme.Current;
        var badge = new Border
        {
            Width = 20,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = Theme.B(t.Card2),
            BorderBrush = Theme.B(t.Card),
            BorderThickness = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -3, -5, 0),
            Child = new FontIcon { Glyph = Glyphs.ClockPlace(place), FontSize = 10, Foreground = Theme.B(t.Text1) },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(badge, place);
        return badge;
    }

    /// <summary>A name to show: "Teammate" until Teams gives one (no TeamMember.Read.All consent yet).</summary>
    private static string NameOf(TeamClock p) => p.Name.Length > 0 ? p.Name : "Teammate";

    /// <summary>First names ("Aya"); when two share one, the first letter of the last name too ("Mohamad H").</summary>
    private static Dictionary<string, string> ShortNames(IReadOnlyList<TeamClock> team)
    {
        static string[] Parts(string n) => n.Split([' ', '.', '_'], StringSplitOptions.RemoveEmptyEntries);
        var first = team.ToDictionary(p => p.UserId, p => Parts(NameOf(p)) is { Length: > 0 } x ? char.ToUpper(x[0][0]) + x[0][1..] : NameOf(p));
        var clash = first.Values.GroupBy(v => v, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return team.ToDictionary(p => p.UserId, p =>
            clash.Contains(first[p.UserId]) && Parts(NameOf(p)) is { Length: > 1 } x ? $"{first[p.UserId]} {char.ToUpper(x[^1][0])}" : first[p.UserId]);
    }

    /// <summary>A teammate's initials in a ring of their state's colour, overlapping the face before it.</summary>
    private static Border Face(TeamClock p, bool first) => new()
    {
        Width = 30,
        Height = 30,
        CornerRadius = new CornerRadius(15),
        BorderThickness = new Thickness(2),
        BorderBrush = Theme.B(StateColor(p.State)),
        Background = Theme.B(Theme.Current.Card),
        Margin = new Thickness(first ? 0 : -9, 0, 0, 0),
        Child = Avatar(p.Name, 26),
    };

    /// <summary>The panel: the user's own actions, then the team today.</summary>
    private UIElement Panel()
    {
        if (_timeOff is { } form) return form.Root;
        var t = Theme.Current;
        var panel = new StackPanel { Spacing = 14, Width = 340 };

        // Own actions.
        var actions = new Grid { ColumnSpacing = 8 };
        void Add(FrameworkElement b, bool hug = false)
        {
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = hug ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(b, actions.ColumnDefinitions.Count - 1);
            actions.Children.Add(b);
        }
        if (_clock.Card is { } card)
        {
            var pause = CrewButton(card.OnBreak ? GlyphIn : GlyphBreak, card.OnBreak ? "End break" : "Start break");
            pause.Click += async (_, _) => { _flyout.Hide(); await _clock.BreakAsync(); };
            var leave = CrewButton(GlyphOut, "Clock out");
            leave.Click += async (_, _) => { _flyout.Hide(); await _clock.ClockOutAsync(); };
            Add(pause);
            // Clock out gets a chevron only when widgets added clock buttons: they're reachable while clocked in too.
            if (WidgetHost.Instance.Buttons(Crew.Core.Widgets.ButtonPlaces.Clock).Count > 0)
            {
                var (pair, more) = SplitButton(leave, "More", primary: false, stretch: true);
                more.Click += (_, _) =>
                {
                    var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
                    AddWidgetItems(menu);
                    menu.ShowAt(more);
                };
                Add(pair);
            }
            else Add(leave);
        }
        else
        {
            // Out: ask for time off (a form in this panel), or clock in.
            var off = CrewButton(GlyphTimeOff, "Time off");
            off.Click += (_, _) =>
            {
                _timeOff = new TimeOffForm(_clock, _root,
                    back: () => { _timeOff = null; _flyout.Content = Panel(); },
                    sent: () => _flyout.Hide());
                _flyout.Content = _timeOff.Root;
            };
            Add(off, hug: true);
            // Clock in · Office, like Merge: one click clocks in at the remembered place (the time card's note); the
            // chevron changes it, and holds the widgets' clock buttons.
            var place = _clock.Place;
            var join = CrewButton(GlyphIn, "Clock in · " + place, primary: true);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(join, "Clock in, " + place.ToLowerInvariant());
            join.Click += async (_, _) =>
            {
                _flyout.Hide();
                if (_clock.NeedsSignIn) await _clock.SignInAgainAsync(thenClockIn: true);
                else await _clock.ClockInAsync();
            };
            var (pair, where) = SplitButton(join, "Where you work today", primary: true, stretch: true, fitLabel: true);
            where.Click += (_, _) => PlaceMenu().ShowAt(where);
            Add(pair);
        }
        actions.IsHitTestVisible = !_clock.Busy;
        actions.Opacity = _clock.Busy ? 0.6 : 1;
        panel.Children.Add(actions);
        if (_clock.Error is { } error)
            panel.Children.Add(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Theme.B(t.Critical) });

        // Team today.
        var team = _clock.Team;
        if (team.Count == 0) return panel;
        var heading = new TextBlock
        {
            Text = ("Team · " + _clock.TeamTitle).ToUpperInvariant(),
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            CharacterSpacing = 60,
            Foreground = Theme.B(t.Text3),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var headRow = new Grid();
        headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headRow.Children.Add(heading);
        if (Minimized)
        {
            // Back to the strip under the title.
            var maximize = new Button
            {
                Content = new FontIcon { Glyph = "", FontSize = 12 }, // FullScreen
                Padding = new Thickness(7, 5, 7, 5),
                Background = Theme.B(t.Card, 0),
                BorderThickness = new Thickness(0),
            };
            maximize.Click += (_, _) => SetMinimized(false);
            Grid.SetColumn(maximize, 1);
            headRow.Children.Add(maximize);
        }
        panel.Children.Add(headRow);
        var rows = new StackPanel { Spacing = 10 };
        var outs = team.Where(p => p.State == ClockState.Out).ToList();
        var shownOut = _showAllOut || outs.Count <= 2 ? outs.Count : 1;
        foreach (var p in team.Where(p => p.State != ClockState.Out).Concat(outs.Take(shownOut)))
            rows.Children.Add(Row(p));
        panel.Children.Add(rows);
        // Last line: "+ 16 more offline" on the left, the attendance bell on the right.
        var foot = new Grid();
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (shownOut < outs.Count)
        {
            var more = new HyperlinkButton { Content = $"+ {outs.Count - shownOut} more offline", Padding = new Thickness(0), Foreground = Theme.B(t.AccentText), VerticalAlignment = VerticalAlignment.Center };
            more.Click += (_, _) => { _showAllOut = true; _flyout.Content = Panel(); };
            foot.Children.Add(more);
        }
        var bell = Bell(13);
        bell.Margin = new Thickness(0, -6, -8, -6); // flush with the times above, without making the line taller
        Grid.SetColumn(bell, 1);
        foot.Children.Add(bell);
        panel.Children.Add(foot);
        return panel;
    }

    /// <summary>One teammate: state marker, name, and since when (in 3h 12m · break 14m · out since 16:40).</summary>
    private static Grid Row(TeamClock p)
    {
        var t = Theme.Current;
        var color = StateColor(p.State);
        var now = DateTimeOffset.Now;
        FrameworkElement marker = p.State switch
        {
            ClockState.Break => new FontIcon { Glyph = GlyphBreak, FontSize = 11, Foreground = Theme.B(color) },
            ClockState.In => new Ellipse { Width = 9, Height = 9, Fill = Theme.B(color) },
            _ => new Ellipse { Width = 9, Height = 9, Stroke = Theme.B(color), StrokeThickness = 1.5 },
        };
        marker.VerticalAlignment = VerticalAlignment.Center;
        marker.HorizontalAlignment = HorizontalAlignment.Center;
        var (since, sinceColor) = p.State switch
        {
            ClockState.In => ((p.Place?.ToLowerInvariant() ?? "online") + " " + Span(now - p.Since), t.Text2),
            ClockState.Break => ("on break " + Span(now - p.Since), t.Warning),
            _ when p.Since == DateTimeOffset.MinValue => ("offline today", t.Text3),
            _ => ($"offline since {p.Since.ToLocalTime():HH:mm}", t.Text3),
        };
        var name = new TextBlock
        {
            Text = NameOf(p),
            Foreground = Theme.B(p.State == ClockState.Out ? t.Text2 : t.Text1),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var right = new TextBlock { Text = since, FontSize = 12.5, Foreground = Theme.B(sinceColor), VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(name, 1);
        Grid.SetColumn(right, 2);
        row.Children.Add(marker);
        row.Children.Add(name);
        row.Children.Add(right);
        return row;
    }
}
