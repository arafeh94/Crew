using Crew.App.Services;
using Crew.Core.Ai;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// What covers an agent's page while it works (the widget builder, Self heal, Idea!): the agent's live steps and
/// Stop; or, while a page loads, the logo animation. One for every agent page, so they all look and behave the same.
/// </summary>
internal sealed class AgentOverlay
{
    private readonly BuildingAnimation _animation = new();
    private readonly AgentTimeline _timeline;
    private readonly Button _stop = CrewButton("", "Stop");
    private readonly StackPanel _working;

    public Grid Root { get; }
    /// <summary>Stop was clicked: the page stops its agent.</summary>
    public event Action? Stop;
    /// <summary>The timeline is running (between <see cref="ShowWorking"/> and <see cref="Hide"/>).</summary>
    public bool Working { get; private set; }

    /// <param name="title">The heading over the steps: "Agent Building", "Agent Healing".</param>
    public AgentOverlay(string title = "Agent Building")
    {
        _timeline = new AgentTimeline(title);
        _stop.HorizontalAlignment = HorizontalAlignment.Center;
        _stop.Click += (_, _) => Stop?.Invoke();
        _working = new StackPanel
        {
            Spacing = 24,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _timeline, _stop },
        };
        Root = new Grid { Background = Theme.B(Theme.Current.Page, 0xEE), Visibility = Visibility.Collapsed, Children = { _animation, _working } };
    }

    /// <summary>A page loading: the logo animation.</summary>
    public void ShowLoading()
    {
        StopTimeline();
        Root.Visibility = _animation.Visibility = Visibility.Visible;
        _working.Visibility = Visibility.Collapsed;
        _animation.Start();
    }

    /// <summary>An agent at work on <paramref name="request"/>: its steps as they come, and Stop.</summary>
    public void ShowWorking(string request)
    {
        _animation.Stop();
        Root.Visibility = _working.Visibility = Visibility.Visible;
        _animation.Visibility = Visibility.Collapsed;
        _stop.IsEnabled = true;
        _timeline.Start(request);
        Working = true;
    }

    /// <summary>The agent's latest step. Call on the UI thread.</summary>
    public void Push(AgentStep step)
    {
        if (Working) _timeline.Push(step);
    }

    /// <summary>Stop was clicked and the agent is being stopped: the button can't be clicked again.</summary>
    public void Stopping() => _stop.IsEnabled = false;

    public void Hide()
    {
        _animation.Stop();
        StopTimeline();
        Root.Visibility = Visibility.Collapsed;
    }

    /// <summary>Off screen (its tab unloaded): the timeline's clock and animation stop; <see cref="ShowWorking"/> starts it again.</summary>
    public void StopTimeline()
    {
        _timeline.Stop();
        Working = false;
    }
}
