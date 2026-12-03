using Crew.Core.Ai;

namespace Crew.Core.Tests.Fakes;

public class FakeRelay : IRelay, IRelayTasks
{
    public List<AskRequest> Requests { get; } = [];
    public Queue<AskResult> Results { get; } = new();
    public List<RelayProviderModels> Models { get; } = [];

    public Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RelayProviderModels>>(Models);

    public Task<AskResult> AskAsync(AskRequest r, CancellationToken ct)
    {
        Requests.Add(r);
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

    public Task<RelayTaskResult> TaskResultAsync(string taskId, int waitSeconds, CancellationToken ct) =>
        Task.FromResult(TaskResults.Count > 0 ? TaskResults.Dequeue() with { TaskId = taskId } : new RelayTaskResult(taskId, "done", "ok", null, [], []));
}
