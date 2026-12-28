using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Crew.Core.Ai;
using Crew.Core.Settings;
using Crew.Core.Updates;

namespace Crew.App.Services;

/// <summary>
/// Setup's first step: gets Relay from My Apps when this PC has none, gives Crew its key and finds the AIs that can answer.
/// Someone without one can get it here too (<see cref="GetAsync"/>). The page shows <see cref="Now"/> and follows <see cref="Changed"/>.
/// </summary>
internal sealed class RelayStart
{
    private readonly ISecretStore secrets;

    public RelayStart(ISecretStore store)
    {
#if CREW_TEST
        store = new InMemory(); // the user's own Crew may read what Windows' store holds: its key stays as it is
        Shown = this;
#endif
        secrets = store;
    }

    public enum Part { Download, Install, Connect, Find }
    public enum At { Start, Working, Ready, NoAi, SigningIn, Failed }

    /// <param name="Part">What it is doing, or what stopped it.</param>
    /// <param name="Done">0 to 1, over all parts.</param>
    public sealed record State(At At, Part Part = Part.Download, double Done = 0, string? Problem = null, AiHelp Ai = default, bool Installing = false);

#if CREW_TEST
    private const string KeyName = "crew-test";
#else
    private const string KeyName = "crew";
#endif
    private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Relay");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private CancellationTokenSource? _cancel;

    public State Now { get; private set; } = new(At.Start);
    public IReadOnlyList<FoundAi> Found { get; private set; } = [];

    /// <summary>On a background thread.</summary>
    public event Action? Changed;

    /// <summary>Relay is on this PC already: setup only connects it.</summary>
    public static bool Here => File.Exists(Path.Combine(Root, "bin", "relay.cmd")) || File.Exists(Path.Combine(Root, "bin", "relay.exe"));

    /// <summary>Crew has a key and Relay is here: the page checks it by itself, without a press on Setup.</summary>
    public bool Connected => Here && secrets.Get(SecretNames.Relay) is { Length: > 0 };

#if CREW_TEST
    public static RelayStart? Shown { get; private set; }

    /// <summary>A state as it would look, for UiTest: nothing is done.</summary>
    public void Pretend(State s, IReadOnlyList<FoundAi> found) { Found = found; Set(s); }

    private sealed class InMemory : ISecretStore
    {
        private readonly Dictionary<string, string> _kept = [];
        public string? Get(string resource) => _kept.GetValueOrDefault(resource);
        public void Set(string resource, string value) => _kept[resource] = value;
        public void Remove(string resource) => _kept.Remove(resource);
    }
#endif

    private void Set(State s) { Now = s; Changed?.Invoke(); }

    /// <summary>Everything, from what this PC has. Never throws: what goes wrong is in <see cref="Now"/>.</summary>
    public Task RunAsync() => WorkAsync(async ct =>
    {
        if (!Here)
        {
            Set(new(At.Working, Part.Download));
            var folder = Path.Combine(Paths.LocalState, "relay-setup");
            try
            {
                var (file, arguments) = await DownloadAsync(folder, ct);
                Set(new(At.Working, Part.Install, 0.55));
                await Outside.RunAsync(RelaySetup.Install(file, arguments, Root), _ => { }, ct);
            }
            finally { try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("setup: relay: " + ex.Message); } }
        }
        Set(new(At.Working, Part.Connect, 0.8));
        await ConnectAsync(ct);
        await FindAsync(ct);
    });

    /// <summary>Installs an AI when it's missing and signs in to it, then goes on by itself.</summary>
    public Task GetAsync(AiHelp ai) => WorkAsync(async ct =>
    {
        Set(new(At.SigningIn, Part.Find, Ai: ai, Installing: true));
        await Outside.RunAsync(RelaySetup.Get(ai), line => { if (line is "signin" or "installing") Set(new(At.SigningIn, Part.Find, Ai: ai, Installing: line == "installing")); }, ct);
        await FindAsync(ct);
    }, backTo: At.NoAi);

    /// <summary>Looks again for an AI that was signed in to elsewhere.</summary>
    public Task LookAsync() => WorkAsync(FindAsync, backTo: At.NoAi);

    public void Cancel() => _cancel?.Cancel();

    private async Task WorkAsync(Func<CancellationToken, Task> work, At backTo = At.Failed)
    {
        _cancel?.Cancel();
        var mine = _cancel = new CancellationTokenSource();
        try { await Task.Run(() => work(mine.Token)); }
        catch (OperationCanceledException) when (mine.IsCancellationRequested)
        {
            if (_cancel == mine) Set(new(backTo == At.Failed ? At.Start : backTo, Part.Find));
        }
        catch (Exception ex)
        {
            Log.Write($"setup: relay: {Now.Part}: {ex}");
            if (_cancel != mine) return;
            var why = ex switch
            {
                OutsideException or RelayStartException => ex.Message,
                HttpRequestException when Now.Part == Part.Download => "My Apps can't be reached. Check the internet connection, then press Retry.",
                _ => ex.Message,
            };
            Set(new(backTo, Now.Part, Problem: why));
        }
    }

    private sealed class RelayStartException(string message) : Exception(message);

    private async Task<(string File, string Arguments)> DownloadAsync(string folder, CancellationToken ct)
    {
        var setup = await new MyAppsReleases(Http).SetupAsync(MyAppsReleases.Relay, ct) ?? throw new RelayStartException("My Apps has no Relay that Crew can check. Update Crew, then try again.");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "RelaySetup.exe");
        using var res = await Http.GetAsync(setup.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var to = File.Create(file))
        await using (var from = await res.Content.ReadAsStreamAsync(ct))
        {
            var buffer = new byte[128 * 1024];
            long got = 0;
            var shown = 0.0;
            for (int n; (n = await from.ReadAsync(buffer, ct)) > 0;)
            {
                sha.AppendData(buffer, 0, n);
                await to.WriteAsync(buffer.AsMemory(0, n), ct);
                got += n;
                var done = setup.Size > 0 ? Math.Min(1, (double)got / setup.Size) * 0.5 : 0;
                if (done - shown < 0.01) continue;
                Set(new(At.Working, Part.Download, shown = done));
            }
        }
        if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(setup.Sha256, StringComparison.OrdinalIgnoreCase)) throw new RelayStartException("The download is damaged. Press Retry.");
        Log.Write("setup: relay " + setup.Version + " downloaded");
        return (file, setup.Arguments);
    }

    /// <summary>The key Crew has stays when Relay takes it; else Relay makes one. It is stored right away: it is shown only once.</summary>
    private async Task ConnectAsync(CancellationToken ct)
    {
        var runs = await RunsAsync(ct);
        if (runs && secrets.Get(SecretNames.Relay) is { Length: > 0 } old && await TakesAsync(old, ct)) return;
        string? key = null;
        await Outside.RunAsync(RelaySetup.Connect(Root, KeyName, start: !runs), line => { if (line.StartsWith("key ", StringComparison.Ordinal)) key = line[4..].Trim(); }, ct);
        for (var i = 0; i < 40 && !await RunsAsync(ct); i++) await Task.Delay(500, ct);
        if (key is null || !await TakesAsync(key, ct)) throw new RelayStartException("Relay didn't take Crew's key. Press Retry.");
        secrets.Set(SecretNames.Relay, key);
        Log.Write("setup: relay connected");
    }

    private static async Task<bool> RunsAsync(CancellationToken ct)
    {
        try { return RelayReleases.InstalledOf(await Http.GetStringAsync(new Uri(RelayClient.DefaultEndpoint, "/health"), ct)) is not null; }
        catch (HttpRequestException) { return false; }
    }

    private static async Task<bool> TakesAsync(string key, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, RelayClient.DefaultEndpoint) { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            return res.StatusCode != HttpStatusCode.Unauthorized;
        }
        catch (Exception ex) when (ex is HttpRequestException or FormatException) { return false; }
    }

    private async Task FindAsync(CancellationToken ct)
    {
        if (Now.At != At.SigningIn) Set(new(At.Working, Part.Find, 0.9));
        await using var relay = new RelayClient(RelayClient.DefaultEndpoint, secrets.Get(SecretNames.Relay) ?? "");
        var models = await relay.RefreshModelsAsync(ct); // Relay also looks for programs that were installed meanwhile
        Found = RelaySetup.Found(models, await relay.SignInsAsync(ct));
        Log.Write("setup: relay found " + (Found.Count == 0 ? "no AI" : string.Join(", ", Found.Select(f => f.Model.Id))));
        Set(new(Found.Count > 0 ? At.Ready : At.NoAi, Part.Find, 1));
    }
}
