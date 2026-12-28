using Crew.App.Views;
using Crew.Core.Ai;
using Microsoft.UI.Xaml;

namespace Crew.App.Services;

/// <summary>
/// The agents at work now, for the Agents panel and its button: those of Ask Claude's conversations, as their events come,
/// and the others Relay runs (started in a terminal or by another program), which it has to be asked for. Every few seconds
/// while the panel is open; else only which of them need an answer, now and then.
/// </summary>
internal sealed class AgentsFeed
{
    private static readonly TimeSpan Often = TimeSpan.FromSeconds(2.5), Seldom = TimeSpan.FromSeconds(15);

    private readonly Func<GitPage?> _git;
    private readonly DispatcherTimer _timer = new() { Interval = Seldom };
    private readonly Dictionary<string, WorkingAgent> _others = [];
    private bool _reading, _open, _told;

    public AgentsFeed(Func<GitPage?> git)
    {
        _git = git;
        _timer.Tick += (_, _) => _ = ReadAsync();
    }

    /// <summary>Those that need an answer first.</summary>
    public IReadOnlyList<WorkingAgent> All { get; private set; } = [];
    public event Action? Changed;

#if CREW_TEST
    /// <summary>Made-up agents instead of the real ones, which a test never lists, stops or answers.</summary>
    public static (IRelay Relay, Func<IReadOnlyList<WorkingAgent>> All)? Demo { get; set; }
#endif

    public IRelay Relay =>
#if CREW_TEST
        Demo?.Relay ??
#endif
        AppHost.Instance.Relay;

    /// <summary>The panel is on screen.</summary>
    public bool Open
    {
        set
        {
            if (_open == value) return;
            _open = value;
            _timer.Interval = value ? Often : Seldom;
            if (value) _ = ReadAsync();
        }
    }

    public void Start()
    {
        GitPage.AgentsChanged += Moved;
        _timer.Start();
        Tell();
    }

    public void Stop()
    {
        GitPage.AgentsChanged -= Moved;
        _timer.Stop();
    }

    /// <summary>Many events can come at once: they're shown together.</summary>
    private void Moved()
    {
        if (_told) return;
        _told = true;
        App.RunOnUi(() => { _told = false; Tell(); });
    }

    private void Tell()
    {
#if CREW_TEST
        All = WorkingAgents.Order(Demo?.All() ?? []);
#else
        All = WorkingAgents.Order([.. _git()?.LiveAgents() ?? [], .. _others.Values]);
#endif
        Changed?.Invoke();
    }

    private async Task ReadAsync()
    {
#if CREW_TEST
        await Task.CompletedTask;
        Tell();
#else
        if (_reading) return;
        _reading = true;
        try
        {
            var (relay, open) = (Relay, _open);
            var asks = await Task.Run(() => relay.TaskRowsAsync("needs_input", CancellationToken.None));
            var running = open && asks is not null ? await Task.Run(() => relay.TaskRowsAsync("running", CancellationToken.None)) : [];
            var rows = WorkingAgents.NotOwn([.. asks ?? [], .. running ?? []], _git()?.OwnTasks() ?? new HashSet<string>(), DateTimeOffset.Now);
            foreach (var row in rows)
            {
                var known = _others.TryGetValue(row.Id, out var agent);
                agent ??= new WorkingAgent(row.Id, AgentRun.Of(row.Id, row.Title, row.Created, null, row.Model, row.Id))
                {
                    Outside = true,
                    Stop = () => relay.StopTaskAsync(row.Id, CancellationToken.None),
                };
                var waits = row.State == "needs_input";
                if (!known || waits)
                {
                    var place = await Task.Run(() => relay.TaskPlaceAsync(row.Id, CancellationToken.None));
                    agent.Folder = place?.Folder ?? agent.Folder;
                    agent.Where = string.Join(" \u00B7 ", new[] { Path.GetFileName(agent.Folder.TrimEnd('\\', '/')), place?.By }.Where(s => s is { Length: > 0 }));
                    if (place?.Asks != agent.Run.Asks) agent.Run.Now(null, place?.Asks); // the same question stays the same: it may be half answered
                }
                else if (agent.Asks) agent.Run.Now(null, null);
                _others[row.Id] = agent;
            }
            foreach (var gone in _others.Keys.Except(rows.Select(r => r.Id)).ToList()) _others.Remove(gone);
            Tell();
        }
        catch (Exception ex) { Log.Error("agents", ex); }
        finally { _reading = false; }
#endif
    }
}
