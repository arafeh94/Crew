using Crew.Core.Ai;

namespace Crew.Core.Tests.Fakes;

public class FakeRelay : IRelay, IRelayTasks
{
    public List<AskRequest> Requests { get; } = [];
    public Queue<AskResult> Results { get; } = new();
    public List<RelayProviderModels> Models { get; } = [];
    /// <summary>What an ask that wants its text as it is written gets, before the answer.</summary>
    public List<string> Writes { get; } = [];

    public Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RelayProviderModels>>(Models);

    /// <summary>Sees each ask while it runs (a folder it names may be gone after).</summary>
    public Action<AskRequest>? OnAsk { get; set; }

    public Task<AskResult> AskAsync(AskRequest r, CancellationToken ct)
    {
        Requests.Add(r);
        OnAsk?.Invoke(r);
        foreach (var soFar in Writes) r.OnText?.Invoke(soFar);
        return Task.FromResult(Results.Dequeue());
    }

    public List<RelayTaskRequest> Runs { get; } = [];
    public List<(string TaskId, string Prompt)> Continues { get; } = [];
    public Queue<RelayTaskResult> TaskResults { get; } = new();
    public Func<string, Task>? OnRun { get; set; }
    public bool ContinueFails { get; set; }
    public string? LastCwd { get; set; }
    private int _next;

    public async Task<string> RunTaskAsync(RelayTaskRequest r, CancellationToken ct)
    {
        Runs.Add(r);
        LastCwd = r.Cwd;
        if (OnRun is not null) await OnRun(r.Cwd);
        return "t" + ++_next;
    }

    public async Task ContinueTaskAsync(string taskId, string prompt, CancellationToken ct)
    {
        if (ContinueFails) throw new RelayTaskException("unknown task " + taskId);
        Continues.Add((taskId, prompt));
        if (OnRun is not null && LastCwd is not null) await OnRun(LastCwd);
    }

    /// <summary>When set, task_result waits for it: lets a test see the round's live steps first.</summary>
    public Task? ResultGate { get; set; }

    public async Task<RelayTaskResult> TaskResultAsync(string taskId, int waitSeconds, CancellationToken ct)
    {
        if (ResultGate is not null) await ResultGate.WaitAsync(TimeSpan.FromSeconds(10), ct);
        return TaskResults.Count > 0 ? TaskResults.Dequeue() with { TaskId = taskId } : new RelayTaskResult(taskId, "done", "ok", null, [], []);
    }

    public List<string> Cancels { get; } = [];

    public Task CancelTaskAsync(string taskId, CancellationToken ct)
    {
        lock (Cancels) Cancels.Add(taskId);
        return Task.CompletedTask;
    }

    /// <summary>The event stream task_log serves; Logs records each (task, since) asked.</summary>
    public string EventLog { get; set; } = "";
    public List<(string TaskId, long Since)> Logs { get; } = [];

    public Task<RelayTaskLog> TaskLogAsync(string taskId, long since, CancellationToken ct)
    {
        lock (Logs) Logs.Add((taskId, since));
        var from = (int)Math.Min(since, EventLog.Length);
        return Task.FromResult(new RelayTaskLog(EventLog[from..], EventLog.Length, false, "running"));
    }
}
