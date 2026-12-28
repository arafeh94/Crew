#if CREW_TEST
using System.Text.Json;
using Crew.Core.Ai;

namespace Crew.App.Services;

/// <summary>Made-up agents for the test copy's Agents panel ("agents" of <see cref="UiTest"/>): "working", "asks" or "none". Nothing of it reaches Relay.</summary>
internal static class UiTestAgents
{
    private static readonly List<WorkingAgent> Now = [];

    public static string Show(string what)
    {
        Now.Clear();
        if (what != "none")
        {
            Add("mona", "Mona", "Reviewer", "claude-opus-5-5", 4, "Check the lockdown gate on the course page", "MA-7143", ["Reading page/course_dashboard/[id].tsx", "Reading page/quiz/[id].tsx", "Searching useLockdown"],
                what == "asks" ? new RelayQuestion("Bash", "Wants to run a command", "npm test -- lockdown") : null);
            Add("omar", "Omar", "Developer", "gpt-5.5-codex", 12, "Add the missing index", "MA-7098", ["Reading api/grades.py", "Editing api/migrations/0042_grades.py"], null);
            Add("lina", "Lina", "Researcher", "claude-sonnet-5", 2, "Find who calls the old endpoint", "Why is the gradebook slow?", ["Searching gradebook_v1"], null);
            Now.Add(new WorkingAgent("task", AgentRun.Of("task", "Fix the broken import in the settings page", DateTimeOffset.Now.AddMinutes(-31), null, "claude-haiku-4-5", "task")) { Outside = true, Where = "web \u00B7 claude", Folder = "web", Stop = () => End("task") });
        }
        AgentsFeed.Demo = (new Relay(), () => [.. Now]);
        Views.GitPage.AgentsMoved();
        return "ok";
    }

    /// <summary>One more step for an agent, as an event brings it.</summary>
    public static string Step(string step)
    {
        Now[1].Run.Steps.Add(step);
        Views.GitPage.AgentsMoved();
        return "ok";
    }

    private static void Add(string key, string name, string role, string model, int minutes, string part, string where, string[] steps, RelayQuestion? asks)
    {
        var run = AgentRun.Of(key, part, DateTimeOffset.Now.AddMinutes(-minutes), name, model, key, role);
        run.Steps.AddRange(steps);
        run.Now(key, asks);
        Now.Add(new WorkingAgent(key, run) { Where = where, Folder = "api", Stop = () => End(key), StopAll = () => End(key), Open = () => { } });
    }

    private static Task<bool> End(string key)
    {
        Now.RemoveAll(a => a.Key == key);
        Views.GitPage.AgentsMoved();
        return Task.FromResult(true);
    }

    private sealed class Relay : IRelay
    {
        public Task<IReadOnlyList<RelayProviderModels>> ModelsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<RelayProviderModels>>([]);
        public Task<AskResult> AskAsync(AskRequest r, CancellationToken ct) => throw new NotSupportedException();

        public Task<bool> RespondAsync(string task, string answer, CancellationToken ct)
        {
            App.RunOnUi(() =>
            {
                Now.Find(a => a.Key == task)?.Run.Now(null, null);
                Views.GitPage.AgentsMoved();
            });
            return Task.FromResult(true);
        }

        public Task<bool> ReadLogAsync(string task, AgentLog log, CancellationToken ct)
        {
            if (log.Next > 0 || Now.Find(a => a.Key == task) is not { } agent) return Task.FromResult(true);
            string[][] lines = [["text", "I'll look at how the page decides this first."], .. agent.Run.Steps.Select(s => new[] { "step", s })];
            log.Add(string.Concat(lines.Select(l => JsonSerializer.Serialize(l) + "\n")), 1);
            return Task.FromResult(true);
        }

        public Task<AgentChanges?> AgentChangesAsync(string task, long firstTurn, long lastTurn, CancellationToken ct) =>
            Task.FromResult<AgentChanges?>(new AgentChanges("", "", "", task == "omar" ? [new AgentFile("api/migrations/0042_grades.py", "A", 31, 0), new AgentFile("api/models.py", "M", 4, 1)] : []));
    }
}
#endif
