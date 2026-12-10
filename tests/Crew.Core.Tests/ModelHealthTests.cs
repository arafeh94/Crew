using Crew.Core.Ai;
using Crew.Core.State;
using Crew.Core.Tests.Fakes;
using Microsoft.Data.Sqlite;
using static Crew.Core.Tests.ChangeDetectorTests;

namespace Crew.Core.Tests;

public sealed class ModelHealthTests : IDisposable
{
    private readonly SqliteConnection _keep;
    private readonly StateStore _state;
    private readonly List<(string Title, string Body, string? Model)> _notes = [];
    private readonly ModelHealth _health;
    private static readonly ModelRef A = new("opencode", "a-free");
    private static readonly ModelRef B = new("claude", "claude-sonnet-5-5");

    public ModelHealthTests()
    {
        var cs = $"Data Source=mh-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _keep = new SqliteConnection(cs);
        _keep.Open();
        _state = new StateStore(cs);
        _health = new ModelHealth(_state, (t, b, m) => _notes.Add((t, b, m)));
    }

    public void Dispose() { _state.Dispose(); _keep.Dispose(); }

    [Theory]
    [InlineData("Rate limit reached, try again in 5 hours", FailureKind.Limited)]
    [InlineData("429 Too Many Requests", FailureKind.Limited)]
    [InlineData("usage limit exceeded; resets at 2026-12-01T05:00:00Z", FailureKind.Limited)]
    [InlineData("model qwen-x not found", FailureKind.Broken)]
    [InlineData("401 Unauthorized: invalid api key", FailureKind.Broken)]
    [InlineData("the model took more than 5 minutes; try again", FailureKind.Slow)]
    [InlineData("Relay is not running", FailureKind.Transient)]
    [InlineData("provider_unreachable: claude-work: command not found: claude", FailureKind.Transient)]
    // A dropped connection is a network blip, not a limit: no hour-long lock.
    [InlineData("read: connection reset by peer", FailureKind.Transient)]
    [InlineData("request failed: read ECONNRESET", FailureKind.Transient)]
    [InlineData("The connection was reset", FailureKind.Transient)]
    [InlineData("Your weekly limit resets Monday 9am", FailureKind.Limited)]
    [InlineData("You're out of messages. It resets in 3 hours", FailureKind.Limited)]
    public void Classify(string error, FailureKind kind) => Assert.Equal(kind, Failures.Classify(error));

    [Fact]
    public void LockFor_ReadsTheWaitFromTheError()
    {
        Assert.Equal(TimeSpan.FromHours(5), Failures.LockFor("limit reached, try again in 5 hours", T0));
        Assert.Equal(TimeSpan.FromMinutes(30), Failures.LockFor("retry after 30 min", T0));
        Assert.Equal(TimeSpan.FromSeconds(120), Failures.LockFor("Retry-After: 120s", T0));
        Assert.Equal(TimeSpan.FromHours(3), Failures.LockFor("quota exhausted, resets at 2026-11-30T12:00:00Z", T0)); // T0 = 09:00Z
        Assert.Equal(Failures.DefaultLimitLock, Failures.LockFor("quota exhausted", T0));
    }

    [Fact]
    public void Limited_LocksUntilReset_ThenAvailableAgain_AndNotifies()
    {
        _health.ReportFailure(A, "rate limit, try again in 5 hours", T0);
        Assert.False(_health.IsAvailable(A, T0.AddHours(4), out var why));
        Assert.Contains("locked until", why);
        Assert.True(_health.IsAvailable(A, T0.AddHours(5).AddMinutes(1), out _));
        Assert.Contains("paused until", Assert.Single(_notes).Title);
        Assert.Equal(A.Id, _notes[0].Model); // Switch model takes the notification to it
    }

    [Fact]
    public void Broken_DisabledUntilReEnabled()
    {
        _health.ReportFailure(B, "model not found", T0);
        Assert.False(_health.IsAvailable(B, T0.AddDays(30), out var why));
        Assert.StartsWith("disabled", why);
        Assert.Equal(B.Id, _notes[0].Model);
        _state.ClearModelState(B.Id);
        Assert.True(_health.IsAvailable(B, T0, out _));
    }

    [Fact]
    public void Transient_NoLock_NoNotification()
    {
        _health.ReportFailure(A, "Relay is not running", T0);
        Assert.True(_health.IsAvailable(A, T0, out _));
        Assert.Empty(_notes);
    }

    [Fact]
    public async Task AskFirst_SkipsLocked_ThenFallsToNext()
    {
        var s = TestSettings();
        s.AiChain = [A, B];
        s.AiFallbackToAuto = false;
        _health.ReportFailure(A, "quota exhausted", DateTimeOffset.UtcNow);
        var relay = new FakeRelay();
        relay.Results.Enqueue(new AskResult("x", null, "claude", "claude-sonnet-5-5", null, 1));
        var (ok, _) = await RelayTargets.AskFirstAsync<string>(relay, "p", null, s, (AskResult r, out string? v) => { v = r.Answer; return v != null; }, CancellationToken.None, _health);
        Assert.NotNull(ok);
        Assert.Equal("claude", Assert.Single(relay.Requests).Provider); // A skipped
    }

    [Fact]
    public async Task AskFirst_BrokenModelGetsDisabled_AndNextIsUsed()
    {
        var s = TestSettings();
        s.AiChain = [A, B];
        s.AiFallbackToAuto = false;
        var relay = new FakeRelay();
        relay.Results.Enqueue(new AskResult(null, null, null, null, "model a-free not found", 1));
        relay.Results.Enqueue(new AskResult("x", null, "claude", "m", null, 1));
        var (ok, _) = await RelayTargets.AskFirstAsync<string>(relay, "p", null, s, (AskResult r, out string? v) => { v = r.Answer; return v != null; }, CancellationToken.None, _health);
        Assert.NotNull(ok);
        Assert.True(_state.GetModelState(A.Id)!.Disabled);
    }

    [Fact]
    public async Task AskFirst_NoReadonlyMode_StopsTheModel_AndTheErrorNamesEveryModel()
    {
        var s = TestSettings();
        s.AiChain = [A, B];
        s.AiFallbackToAuto = false;
        _health.ReportFailure(A, "Free usage limit reached", DateTimeOffset.UtcNow);
        var relay = new FakeRelay();
        relay.Results.Enqueue(new AskResult(null, null, null, null, "no_readonly_mode: claude", 1));
        var (ok, error) = await RelayTargets.AskFirstAsync<string>(relay, "p", null, s, (AskResult r, out string? v) => { v = r.Answer; return v != null; }, CancellationToken.None, _health);

        Assert.Null(ok);
        Assert.True(_state.GetModelState(B.Id)!.Disabled);
        Assert.Contains("opencode / a-free is locked until", error);
        Assert.Contains("claude / claude-sonnet-5-5: this provider can't answer in read-only mode", error);
        Assert.Contains("read-only mode", _notes.Last().Body);
    }

    [Fact]
    public void EffectiveChain_LegacyPinned_AndAutoFallback()
    {
        var s = TestSettings();
        Assert.Equal(new[] { "auto" }, s.EffectiveChain().Select(m => m.Id));
        s.AiProvider = "p"; s.AiModel = "m";
        Assert.Equal(new[] { "p/m", "auto" }, s.EffectiveChain().Select(m => m.Id));
        s.AiChain = [A, B]; s.AiFallbackToAuto = false;
        Assert.Equal(new[] { A.Id, B.Id }, s.EffectiveChain().Select(m => m.Id));
    }

    [Fact]
    public void Notifications_AddListDismiss()
    {
        var id = _state.AddNotification("t1", "b1", "x/y", T0);
        _state.AddNotification("t2", "b2", null, T0.AddMinutes(1));
        Assert.Equal(new[] { "t2", "t1" }, _state.OpenNotifications().Select(n => n.Title));
        _state.DismissNotification(id);
        Assert.Equal("t2", Assert.Single(_state.OpenNotifications()).Title);
        _state.DismissAllNotifications();
        Assert.Empty(_state.OpenNotifications());
    }
}
