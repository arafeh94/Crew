using Crew.Core.Ai;

namespace Crew.Core.Tests;

public class RelayTaskTests
{
    [Fact]
    public void ParseTaskResult_reads_state_answer_error_and_changes()
    {
        var r = RelayClient.ParseTaskResult("""
            {"task_id":"t1","state":"done","answer":"ok","error":null,
             "changes":{"added":["index.html"],"modified":["app.js"],"deleted":[]}}
            """);
        Assert.Equal("t1", r.TaskId);
        Assert.Equal("done", r.State);
        Assert.Equal("ok", r.Answer);
        Assert.Null(r.Error);
        Assert.Equal(["index.html"], r.Added);
        Assert.Equal(["app.js"], r.Modified);
    }

    [Fact]
    public void ParseTaskResult_running_task_has_no_changes()
    {
        var r = RelayClient.ParseTaskResult("""{"task_id":"t1","state":"running","changes":null}""");
        Assert.Equal("running", r.State);
        Assert.Empty(r.Added);
        Assert.Empty(r.Modified);
    }

    [Fact]
    public void ParseTaskResult_failed_task_carries_the_error()
    {
        var r = RelayClient.ParseTaskResult("""{"task_id":"t1","state":"failed","error":"quota exceeded"}""");
        Assert.Equal("failed", r.State);
        Assert.Equal("quota exceeded", r.Error);
    }
}
