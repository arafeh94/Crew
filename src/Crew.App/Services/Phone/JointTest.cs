#if CREW_TEST
using System.Net;
using System.Reflection;
using System.Text.Json;
using Crew.Core.Settings;

namespace Crew.App.Services;

/// <summary>
/// Only in the test copy, and only with a joint-test.json beside its settings: the phone goes through the real My Apps SDK to
/// an accounts server on this PC, and Teams and Jira are a stand-in on this PC too. Nothing here can reach another computer.
/// {"server": the accounts server, "myApps": the stand-in's exe, "pipe": its pipe, "graph": what answers for graph.microsoft.com, "jira": Jira's key,
/// "path": the folder of the stand-in gh, "port": where UiTest listens}.
/// </summary>
internal static class JointTest
{
    private sealed record Setup(string Server, string MyApps, string Pipe, string Graph, string Jira, string Path, int Port);

    private static readonly Setup? With = Read();
    private static readonly List<Timer> Timers = [];

    public static bool On => With is not null;

    /// <summary>Its own, so that another test copy can run beside it.</summary>
    public static int Port => With?.Port ?? 4893;

    private static Setup? Read()
    {
        var file = Path.Combine(Paths.LocalState, "joint-test.json");
        if (!File.Exists(file)) return null;
        var with = JsonSerializer.Deserialize<Setup>(File.ReadAllText(file), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        foreach (var at in new[] { with.Server, with.Graph })
            if (!new Uri(at).IsLoopback) throw new InvalidOperationException("The joint test talks only to this PC.");
        // Whatever else would like to use the network finds a door that isn't there; this PC itself is reached without it.
        HttpClient.DefaultProxy = new WebProxy("http://127.0.0.1:9", BypassOnLocal: true);
        Environment.SetEnvironmentVariable("PATH", with.Path + ";" + Environment.GetEnvironmentVariable("PATH")); // gh is the stand-in
        return with;
    }

    /// <summary>The real SDK, at the server on this PC; null when there is no joint test.</summary>
    public static MyAppsPhoneCloud? Cloud(string folder) =>
        With is null ? null : new(folder, o => (o.Server, o.MyApps, o.MyAppsPipe) = (With.Server, With.MyApps, With.Pipe));

    /// <summary>Keys in a file of the test's own: Windows' store is never written, whoever else reads it.</summary>
    public static ISecretStore? Secrets() => With is null ? null : new Keys(Path.Combine(Paths.LocalState, "joint-test-keys.json"), With.Jira);

    private sealed class Keys(string file, string jira) : ISecretStore
    {
        private readonly Dictionary<string, string> _all = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))! : [];
        public string? Get(string resource) { lock (_all) return resource == SecretNames.Jira ? jira : _all.GetValueOrDefault(resource); }
        public void Set(string resource, string value) { lock (_all) { _all[resource] = value; File.WriteAllText(file, JsonSerializer.Serialize(_all)); } }
        public void Remove(string resource) { lock (_all) { _all.Remove(resource); File.WriteAllText(file, JsonSerializer.Serialize(_all)); } }
    }

    /// <summary>What the test copy leaves alone otherwise: the board, the clock, the chats and the calendar.</summary>
    public static void Start()
    {
        if (With is null) return;
        var host = AppHost.Instance;
        if (!new Uri(host.Settings.JiraBaseUrl).IsLoopback) throw new InvalidOperationException("The joint test's Jira must be on this PC.");
        foreach (var teams in new object[] { TeamsClock.Instance, TeamsChat.Instance, TeamsCalendar.Instance })
            foreach (var f in teams.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Where(f => f.FieldType == typeof(HttpClient)))
                f.SetValue(teams, new HttpClient(new Stand(new Uri(With.Graph))) { Timeout = TimeSpan.FromSeconds(30) });
        var loop = new PollLoop();
        host.RefreshHook = loop.TickAsync;
        loop.Start();
        TeamsClock.Instance.Start();
        TeamsCalendar.Instance.Start();
        Timers.Add(new Timer(_ => _ = TeamsChat.Instance.RefreshAsync(CancellationToken.None), null, 2000, 5000));
    }

    /// <summary>Microsoft's address becomes the stand-in's; any other is refused.</summary>
    private sealed class Stand(Uri graph) : DelegatingHandler(new SocketsHttpHandler { UseProxy = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri is { Host: "graph.microsoft.com" } at) request.RequestUri = new Uri(graph, at.PathAndQuery);
            else if (request.RequestUri is not { IsLoopback: true }) throw new HttpRequestException("The joint test talks only to this PC.");
            return base.SendAsync(request, ct);
        }
    }
}
#endif
