using System.Collections.Concurrent;
using Crew.Core.Ai;
using Crew.Core.Changes;
using Crew.Core.Signals;
using Crew.Core.State;

namespace Crew.App.Services;

/// <summary>
/// The decision provider (Settings → Models → Decision model, e.g. Jeff) attached to the broadcast: it hears every
/// signal, and where a decision rule covers one, asks the rule's model and does the action its answer means. Jeff
/// first: for a signal that comes with a notification, its decision replaces what the Inbox rules would do (they
/// apply when it isn't sure, fails, or answers something that means no action). Every decision is logged.
/// </summary>
public sealed class DecisionHub
{
    private readonly AppHost _host;
    private readonly ConcurrentDictionary<string, DecisionFunction> _functions = new(); // provider/model → what it needs
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(45);

    /// <summary>The kinds that arrive with a notification (the Inbox's), which <see cref="Claim"/> handles.</summary>
    private static readonly HashSet<string> WithNotification =
        [SignalKinds.Comment, SignalKinds.Reply, SignalKinds.Status, SignalKinds.Assigned, SignalKinds.Unassigned, SignalKinds.Started, SignalKinds.Notice];

    public DecisionHub(AppHost host)
    {
        _host = host;
        CrewBus.Published += OnSignal;
    }

    /// <summary>Raised (on the UI thread) after a decision is logged.</summary>
    public event Action? Decided;

    /// <summary>
    /// A signal with a notification: when a rule covers it, the decision model decides first and then
    /// <paramref name="deliver"/> runs (on the UI thread) with its outcome, or null for the Inbox rules' own; it
    /// returns the kept notification's id. False: no rule covers it, deliver it now as usual.
    /// </summary>
    public bool Claim(CrewSignal s, Func<InboxRules.Outcome?, long?> deliver)
    {
        if (Covering(s) is not { } match) return false;
        _ = Task.Run(async () =>
        {
            var d = await DecideAsync(s, match.Rule, match.Provider);
            App.RunOnUi(() =>
            {
                long? id = null;
                try { id = deliver(d.Action is { } a ? DecisionEngine.Outcome(a) : null); }
                catch (Exception ex) { Log.Write("decision: delivering: " + ex.Message); }
                Logged(d with { ToastId = d.Action is null ? null : id });
            });
        });
        return true;
    }

    /// <summary>A signal without a notification of its own: an action that notifies makes one.</summary>
    private void OnSignal(CrewSignal s)
    {
        if (WithNotification.Contains(s.Kind) || Covering(s) is not { } match) return;
        _ = Task.Run(async () =>
        {
            var d = await DecideAsync(s, match.Rule, match.Provider);
            App.RunOnUi(() =>
            {
                long? id = null;
                if (d.Action is { } a && DecisionEngine.Notifies(a))
                {
                    try { id = Toasts.ShowDecided(s, DecisionEngine.Outcome(a)); }
                    catch (Exception ex) { Log.Write("decision: notifying: " + ex.Message); }
                }
                Logged(d with { ToastId = id });
            });
        });
    }

    private (DecisionRule Rule, string Provider)? Covering(CrewSignal s)
    {
        if (!_host.Jeff.Configured) return null; // Jeff isn't set up: no decisions, the Inbox rules as usual
        return DecisionEngine.RuleFor(s, _host.Settings.DecisionRules) is { } rule ? (rule, "jeff") : null;
    }

    private void Logged(StateStore.Decision d)
    {
        try { _host.State.AddDecision(d); }
        catch (Exception ex) { Log.Write("decision log: " + ex.Message); }
        Decided?.Invoke();
    }

    /// <summary>Asks the rule's model about the signal; never throws (a failure is logged as the decision's error).</summary>
    private async Task<StateStore.Decision> DecideAsync(CrewSignal s, DecisionRule rule, string provider)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("Decision rule", s.IssueKey);
        var d = new StateStore.Decision(0, null, s.Kind, s.Title, s.IssueKey, rule.Model, null, null, null, null, DateTimeOffset.UtcNow);
        using var cts = new CancellationTokenSource(Limit);
        try
        {
            var f = await FunctionAsync(rule.Model, cts.Token);
            var context = new Dictionary<string, string>(_host.Settings.DecisionContexts.GetValueOrDefault(rule.Model) ?? []);
            Fill(f, context);
            var prompt = DecisionSetup.Prompt(f, s.Text, context, DecisionSetup.Actions);
            var answer = await _host.Jeff.DecideAsync(rule.Model, prompt, cts.Token);
            if (answer.Value.Length == 0) return d with { Error = "no answer" };
            d = d with { Answer = answer.Value, Confidence = answer.Confidence };
            return DecisionEngine.Sure(answer, _host.Settings.DecisionMinConfidence) ? d with { Action = DecisionEngine.ActionFor(rule, answer.Value) } : d;
        }
        catch (OperationCanceledException) { return d with { Error = $"no answer within {Limit.TotalSeconds:0} seconds" }; }
        catch (Exception ex) { return d with { Error = ex.Message }; }
    }

    /// <summary>What a Jeff function needs (its input, context fields, labels), read once per function.</summary>
    /// <param name="jeff">Jeff with another key (Settings, before Save); the app's own by default.</param>
    public async Task<DecisionFunction> FunctionAsync(string model, CancellationToken ct, JeffClient? jeff = null)
    {
        if (_functions.TryGetValue(model, out var known)) return known;
        jeff ??= _host.Jeff;
        if (!jeff.Configured) throw new InvalidOperationException(JeffClient.NotConfigured);
        var described = await jeff.DescribeAsync(model, ct) ?? throw new InvalidOperationException($"Jeff has no function {model}.");
        var f = DecisionSetup.Parse(described) ?? throw new InvalidOperationException($"Jeff doesn't describe {model}.");
        return _functions[model] = f;
    }

    /// <summary>Fields Crew knows at the moment of deciding: today's date.</summary>
    private static void Fill(DecisionFunction f, Dictionary<string, string> context)
    {
        foreach (var field in f.Context)
            if (field.Name is "today" or "date" or "current_date" && !context.ContainsKey(field.Name))
                context[field.Name] = DateTime.Now.ToString("dddd d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
    }
}
