using System.Text.Json.Nodes;
using Crew.Core.Phone;
using Crew.Core.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace Crew.Core.Tests;

public sealed class PhoneHubTests : IDisposable
{
    private sealed class Work : IPhoneWork
    {
        public List<PhoneArea> Areas = [];
        public List<string> Live = [];
        public List<PhoneCommand> Did = [];
        public string PcName => "WORK-PC";
        public string Version => "1.0";
        public Task PublishAsync(PhoneArea area, PhonePublisher to, CancellationToken ct)
        {
            lock (Areas) Areas.Add(area);
            if (area == PhoneArea.Board) to.Sync("issue", [PhoneRecord.Of("issue", "A-1", ("title", "One"))]);
            return Task.CompletedTask;
        }
        public Task LiveAsync(string type, string key, PhonePublisher to, CancellationToken ct) { lock (Live) Live.Add(type + " " + key); return Task.CompletedTask; }
        public Task<PhoneOutcome> RunAsync(PhoneCommand command, PhonePublisher to, CancellationToken ct) { lock (Did) Did.Add(command); return Task.FromResult(PhoneOutcome.Done()); }
    }

    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);
    private readonly TempFolder _folder = new();
    private readonly FakeTimeProvider _time = new(T0);
    private readonly Work _work = new();
    private FakePhoneCloud _cloud = new();
    private int _clouds, _secrets;

    public void Dispose() => _folder.Dispose();

    private PhoneHub Hub() => new(_work, () => { _clouds++; return _cloud; }, () => { _secrets++; return new PhoneIds(new byte[32]); }, _folder.At("phone"), _time);

    private PhoneChange Phone(string id = "f1", string? looking = null) => new("r_" + id, PhoneRecord.Of("phone", id, ("name", "Pixel 9"), ("seenAt", _time.GetUtcNow()),
        ("looking", looking is null ? null : new JsonObject { ["t"] = "thread", ["k"] = looking })).ToText());

    private static PhoneChange OtherPc(DateTimeOffset since) =>
        new("p_ffffffffffffffffffffffffffffffff", PhoneRecord.Of("pc", "other", ("name", "HOME-PC"), ("since", since), ("on", true)).ToText());

    private PhoneChange Request(string id, string what = "refresh") =>
        new(id, PhoneRecord.Of("request", id, ("do", what), ("args", new JsonObject()), ("until", _time.GetUtcNow().AddSeconds(20))).ToText());

    [Fact]
    public async Task Off_means_nothing_is_created()
    {
        var hub = Hub();
        hub.Start();
        hub.Mark(PhoneArea.All);
        hub.Tick();
        await hub.IdleAsync();
        _ = (hub.State, hub.Status, hub.Email, hub.Name, hub.Other, hub.SomeoneLooks); // what Settings reads
        hub.Close(TimeSpan.FromSeconds(1));
        Assert.Equal(PhoneState.Off, hub.State);
        Assert.Equal((0, 0), (_clouds, _secrets));
        Assert.Empty(_work.Areas);
        Assert.False(Directory.Exists(_folder.At("phone")));
    }

    [Fact]
    public async Task A_sign_in_that_fails_leaves_it_off_with_nothing_behind()
    {
        _cloud = new() { IsSignedIn = false, SignInFails = new InvalidOperationException("My Apps isn't there") };
        var hub = Hub();
        await Assert.ThrowsAsync<InvalidOperationException>(() => hub.SignInAsync(default));
        Assert.Equal(PhoneState.Off, hub.State);
        Assert.True(_cloud.Disposed);
        Assert.False(_cloud.Started);
        Assert.False(Directory.Exists(_folder.At("phone")));
    }

    [Fact]
    public async Task On_it_publishes_each_area_once_until_it_changes()
    {
        var hub = Hub();
        await hub.SignInAsync(default);
        Assert.True(_cloud.Started);
        hub.Tick();
        await hub.IdleAsync();
        hub.Tick();
        await hub.IdleAsync();
        Assert.Equal(10, _work.Areas.Count);
        Assert.Equal(10, _work.Areas.Distinct().Count());
        hub.Mark(PhoneArea.Board);
        hub.Tick();
        await hub.IdleAsync();
        Assert.Equal(11, _work.Areas.Count);
        Assert.Single(_cloud.Log, c => c.Text?.Contains("\"issue\"") == true);
    }

    [Fact]
    public async Task A_phone_that_looks_is_answered_and_without_one_there_is_no_heartbeat()
    {
        var hub = Hub();
        await hub.SignInAsync(default);
        var before = _cloud.Records("pc").Single().Number("seenAt");
        for (var i = 0; i < 100; i++) { _time.Advance(TimeSpan.FromSeconds(1)); hub.Tick(); }
        Assert.Equal(before, _cloud.Records("pc").Single().Number("seenAt"));
        _cloud.Arrive(Phone());
        Assert.Equal(_time.GetUtcNow().ToUnixTimeMilliseconds(), _cloud.Records("pc").Single().Number("seenAt"));
    }

    [Fact]
    public async Task Live_parts_only_while_a_phone_looks()
    {
        var hub = Hub();
        await hub.SignInAsync(default);
        hub.Tick();
        await hub.IdleAsync();
        Assert.Empty(_work.Live);
        _cloud.Arrive(Phone(looking: "abc"));
        hub.Tick();
        await hub.IdleAsync();
        Assert.Equal(["thread abc"], _work.Live);
        _time.Advance(TimeSpan.FromMinutes(2));
        hub.Tick();
        await hub.IdleAsync();
        Assert.Single(_work.Live);
    }

    [Fact]
    public async Task A_new_phone_is_told_once()
    {
        var told = new List<string>();
        var hub = Hub();
        hub.NewPhone += told.Add;
        await hub.SignInAsync(default);
        _cloud.Arrive(Phone());
        _cloud.Arrive(Phone());
        Assert.Equal(["Pixel 9"], told);
        _cloud = new();
        hub = Hub(); // after a restart too
        hub.NewPhone += told.Add;
        hub.Start();
        _cloud.Arrive(Phone());
        Assert.Single(told);
        _cloud.Arrive(Phone("f2"));
        Assert.Equal(2, told.Count);
    }

    [Fact]
    public async Task The_PC_turned_on_last_serves_and_the_other_stops_also_after_a_restart()
    {
        var hub = Hub();
        await hub.SignInAsync(default);
        _cloud.Arrive(OtherPc(T0.AddHours(-1))); // turned on earlier: it's the one that stops
        Assert.Equal(PhoneState.Serving, hub.State);
        _time.Advance(TimeSpan.FromMinutes(1));
        _cloud.Arrive(Request("r_1"), OtherPc(T0.AddSeconds(30))); // in one delivery: not done here any more
        await hub.IdleAsync();
        Assert.Equal(PhoneState.OtherServes, hub.State);
        Assert.Equal("HOME-PC", hub.Other);
        Assert.Empty(_work.Did);
        var sent = _cloud.Log.Count;
        _cloud.Arrive(Phone());
        hub.Mark(PhoneArea.All);
        hub.Tick();
        await hub.IdleAsync();
        Assert.Equal(sent, _cloud.Log.Count);

        _cloud = new();
        hub = Hub();
        hub.Start();
        Assert.Equal(PhoneState.OtherServes, hub.State);
        hub.TurnOn(); // "Use this PC"
        Assert.Equal(PhoneState.Serving, hub.State);
        Assert.True(_cloud.Records("pc").Single().Number("since") > T0.AddSeconds(30).ToUnixTimeMilliseconds());
        Assert.True(_cloud.Everything > 0); // the other PC's records come again, to be cleaned up
    }

    [Fact]
    public async Task Requests_are_done_and_answered()
    {
        var hub = Hub();
        await hub.SignInAsync(default);
        _cloud.Arrive(Request("r_1"));
        await hub.IdleAsync();
        Assert.IsType<PhoneCommand.Refresh>(Assert.Single(_work.Did));
        Assert.Equal("done", _cloud.Records("result").Single().Text("state"));
        Assert.Contains(_cloud.Log, c => c is { Id: "r_1", Text: null });
    }

    [Fact]
    public async Task Closing_and_turning_off_say_so()
    {
        var hub = Hub();
        await hub.SignInAsync(default);
        hub.Close(TimeSpan.Zero);
        Assert.False((bool)_cloud.Records("pc").Single().Data["on"]!);
        Assert.True(_cloud.Disposed);
        _cloud = new();
        hub = Hub();
        hub.Start();
        Assert.True((bool)_cloud.Records("pc").Single().Data["on"]!);
        hub.TurnOff();
        Assert.False((bool)_cloud.Records("pc").Single().Data["on"]!);
        Assert.Equal(PhoneState.Off, hub.State);
        var sent = _cloud.Log.Count;
        _cloud.Arrive(Phone(), Request("r_9"));
        hub.Tick();
        await hub.IdleAsync();
        Assert.Equal(sent, _cloud.Log.Count);
        for (var i = 0; i < 400 && !_cloud.Disposed; i++) await Task.Delay(5);
        Assert.True(_cloud.Disposed); // the SDK is gone too
    }

    [Fact]
    public async Task Signing_out_leaves_nothing()
    {
        var hub = Hub();
        await hub.SignInAsync(default);
        _cloud.Arrive(Phone(), Request("r_1"));
        await hub.IdleAsync();
        await hub.SignOutAsync();
        Assert.Equal(PhoneState.Off, hub.State);
        Assert.False(_cloud.IsSignedIn);
        Assert.True(_cloud.Disposed);
        Assert.Empty(Directory.GetFiles(_folder.At("phone"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Signed_out_elsewhere_it_stops_and_says_so()
    {
        var hub = Hub();
        await hub.SignInAsync(default);
        _cloud.Out();
        Assert.Equal(PhoneState.SignedOut, hub.State);
        _work.Areas.Clear();
        hub.Mark(PhoneArea.All);
        hub.Tick();
        await hub.IdleAsync();
        Assert.Empty(_work.Areas);
    }
}
