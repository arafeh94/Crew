using Crew.App.Services;
using Crew.Core.Teams;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// The clock panel's time off request: a reason (the team's own Shifts reasons), the first and last day, a note, Send.
/// Teams files it as a pending request for the team's managers, the same as one made in the Shifts app. One instance is
/// kept while the panel shows it, so the clock's refreshes (which rebuild the panel) don't wipe what was typed.
/// </summary>
public sealed class TimeOffForm
{
    private const string GlyphBack = "", GlyphSend = "";

    private readonly TeamsClock _clock;
    private readonly FrameworkElement _anchor;
    private readonly Action _sent;
    private readonly GridPicker _reason = new(columns: 2) { Placeholder = "Pick a reason" };
    private readonly Grid _reasonHost = new();
    private readonly CalendarDatePicker _from = DateBox("First day");
    private readonly CalendarDatePicker _to = DateBox("Last day");
    private readonly TextBox _note = new()
    {
        PlaceholderText = "Optional",
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 60,
        MaxHeight = 120,
    };
    private readonly Button _send = CrewButton(GlyphSend, "Send", primary: true);
    private IReadOnlyList<TimeOffReason> _reasons = [];

    public FrameworkElement Root { get; }

    /// <param name="anchor">An element that stays in the window (the clock chips), for toasts after the panel closes.</param>
    /// <param name="back">Back to the clock panel.</param>
    /// <param name="sent">Teams took the request (the panel closes).</param>
    public TimeOffForm(TeamsClock clock, FrameworkElement anchor, Action back, Action sent)
    {
        _clock = clock;
        _anchor = anchor;
        _sent = sent;
        var t = Theme.Current;

        var backButton = IconButton(new FontIcon { Glyph = GlyphBack, FontSize = 12 }, "Back");
        backButton.Width = backButton.Height = 28;
        backButton.Click += (_, _) => back();
        var heading = new TextBlock
        {
            Text = "TIME OFF",
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            CharacterSpacing = 60,
            Foreground = Theme.B(t.Text3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(-6, -4, 0, 0), Children = { backButton, heading } };

        // While Teams lists the reasons: a bone where the picker goes.
        _reasonHost.Children.Add(Bone(0, 32, 4));
        if (_reason.Root is FrameworkElement picker) picker.HorizontalAlignment = HorizontalAlignment.Stretch;

        var today = new DateTimeOffset(DateTime.Today);
        _from.Date = today;
        _to.Date = today;
        _from.HorizontalAlignment = _to.HorizontalAlignment = HorizontalAlignment.Stretch;
        _from.DateChanged += (_, e) =>
        {
            // The last day follows the first when it would come before it.
            if (e.NewDate is { } first && (_to.Date is not { } last || last.Date < first.Date)) _to.Date = first;
        };
        var days = new Grid { ColumnSpacing = 8 };
        days.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        days.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var fromField = Field("From", _from);
        var toField = Field("To", _to);
        Grid.SetColumn(toField, 1);
        days.Children.Add(fromField);
        days.Children.Add(toField);

        _send.HorizontalAlignment = HorizontalAlignment.Stretch;
        _send.Click += async (_, _) => await SendAsync();

        Root = new StackPanel
        {
            Spacing = 12,
            Width = 340,
            Children = { head, Field("Reason", _reasonHost), days, Field("Note for your manager", _note), _send },
        };
        _ = LoadAsync(back);
    }

    private async Task LoadAsync(Action back)
    {
        try
        {
            _reasons = await _clock.TimeOffReasonsAsync();
        }
        catch (Exception ex)
        {
            Log.Write("teams clock: time off reasons: " + ex.Message);
            Toast(_anchor, ex.Message, error: true);
            back();
            return;
        }
        if (_reasons.Count == 0)
        {
            Toast(_anchor, "This team has no time off reasons yet. A Shifts owner adds them in Shifts → Settings.", error: true);
            back();
            return;
        }
        _reason.Set([.. _reasons.Select(r => (r.Id, r.Name, Glyphs.TimeOff(r.Icon)))], _reasons.Count == 1 ? _reasons[0].Id : "");
        _reasonHost.Children.Clear();
        _reasonHost.Children.Add(_reason.Root);
    }

    private async Task SendAsync()
    {
        if (_reasons.FirstOrDefault(r => r.Id == _reason.Selected) is not { } reason)
        {
            Toast(_anchor, "Pick a reason first.", error: true);
            return;
        }
        if (_from.Date is not { } from)
        {
            Toast(_anchor, "Pick the first day.", error: true);
            return;
        }
        var first = DateOnly.FromDateTime(from.Date);
        var last = _to.Date is { } to ? DateOnly.FromDateTime(to.Date) : first;
        if (last < first) (first, last) = (last, first);

        Root.IsHitTestVisible = false;
        Root.Opacity = 0.6;
        try
        {
            await _clock.RequestTimeOffAsync(reason, first, last, _note.Text);
            Toast(_anchor, $"Time off requested: {reason.Name}, {Days(first, last)}. Your manager answers in Teams.");
            _sent();
        }
        catch (Exception ex)
        {
            Log.Write("teams clock: time off: " + ex.Message);
            Toast(_anchor, ex.Message, error: true);
        }
        finally
        {
            Root.IsHitTestVisible = true;
            Root.Opacity = 1;
        }
    }

    /// <summary>"Thu 24 Dec", or "24 Dec – 26 Dec".</summary>
    private static string Days(DateOnly first, DateOnly last) =>
        first == last ? first.ToString("ddd d MMM") : $"{first:d MMM} – {last:d MMM}";
}
