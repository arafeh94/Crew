using Crew.App.Services;
using Crew.Core.Ai;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// What Claude is doing, in its conversation right under the last message: its name, the steps it took
/// (<see cref="StepsList"/>), the one it's on with its command and clock, then how long it has been at it and with which
/// model. Once the answer is being written the steps fold into "N steps". Hidden once it's done: the answer keeps them.
/// </summary>
internal sealed class AgentStatus
{
    /// <summary>Steps in sight before the older ones fold.</summary>
    private const int Shown = 5;

    private readonly StackPanel _name;
    private readonly StepsList _done;
    private readonly StepRow _now;
    private IReadOnlyList<WorkStep> _steps = [];
    private readonly TextBlock _meta = new() { FontSize = 11.5, Margin = new Thickness(24, 2, 0, 0) };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    /// <summary>A command's output is looked at every so many ticks.</summary>
    private const int LookEvery = 5;
    private int _ticks;
    private DateTimeOffset _started;
    private string? _by;

    public StackPanel Root { get; }

    /// <param name="stop">Stops one command of the answer being made; false when it couldn't.</param>
    public AgentStatus(Func<WorkStep, Task<bool>> stop)
    {
        var p = Theme.Current;
        (_done, _now) = (new StepsList(stop), new StepRow(now: true, stop));
        _name = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            Margin = new Thickness(0, 0, 0, 4),
            Children = { WindowHelpers.AiMark(13, accent: true), new TextBlock { Text = "Crew AI", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(p.Text1) } },
        };
        _meta.Foreground = Theme.B(p.Text3);
        _now.Root.Margin = new Thickness(-StepRow.Side, 0, 0, 0);
        Root = new StackPanel { Spacing = 2, Visibility = Visibility.Collapsed, Children = { _name, _done.Root, _now.Root, _meta } };
        _clock.Tick += (_, _) =>
        {
            if (++_ticks % LookEvery == 0) LookAtOutput();
            ShowClock();
        };
        // Not ticking for a page that isn't on screen.
        Root.Unloaded += (_, _) => _clock.Stop();
        Root.Loaded += (_, _) => { if (Root.Visibility == Visibility.Visible) _clock.Start(); };
    }

    /// <summary>
    /// It works: since <paramref name="since"/>, by <paramref name="by"/> (the model), on this. <paramref name="steps"/>:
    /// the steps it took so far, oldest first (the last is the one it's on while it's still "Thinking"); "Writing" folds them.
    /// </summary>
    /// <param name="named">What it said stands over this under its name already.</param>
    public void Show(string label, string detail, DateTimeOffset since, string? by, IReadOnlyList<WorkStep> steps, bool named = false)
    {
        var (who, which, claude) = RelayAgentCli.Speaker(by);
        (_started, _by, _steps) = (since, by is null ? null : claude ? which ?? who : by, steps);
        var writing = label == "Writing";
        var onStep = label == "Thinking" && steps is [.., { Stopped: false }];
        _done.Show(steps, onStep ? steps.Count - 1 : steps.Count, writing ? 0 : Shown);
        if (onStep) _now.Show(steps[^1]);
        else _now.Show($"{label} {detail}".Trim());
        _name.Visibility = writing || named ? Visibility.Collapsed : Visibility.Visible; // the answer above it carries the name
        Root.Visibility = Visibility.Visible;
        ShowClock();
        _clock.Start();
    }

    public void Hide()
    {
        _clock.Stop();
        Root.Visibility = Visibility.Collapsed;
    }

    internal static string Time(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    /// <summary>How much the running commands have written: one that writes nothing may be waiting for input.</summary>
    private void LookAtOutput()
    {
        var logs = _steps.Where(s => s is { Runs: true, Log: not null }).ToList();
        if (logs.Count == 0) return;
        var ui = Root.DispatcherQueue;
        _ = Task.Run(() =>
        {
            foreach (var step in logs)
            {
                try
                {
                    using var file = File.OpenHandle(step.Log!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var length = RandomAccess.GetLength(file);
                    ui.TryEnqueue(() => step.Wrote(length, DateTimeOffset.Now));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // it just ended
            }
        });
    }

    private void ShowClock()
    {
        _done.Refresh(DateTimeOffset.Now);
        _now.Refresh(DateTimeOffset.Now);
        _meta.Text = string.Join(" \u00B7 ", new[] { Time(DateTimeOffset.Now - _started), _by }.Where(x => !string.IsNullOrEmpty(x)));
    }
}
