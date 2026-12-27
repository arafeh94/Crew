using Crew.Core.Teams;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Broker;
using Microsoft.Identity.Client.Extensions.Msal;

namespace Crew.App.Services;

/// <summary>
/// Clock in and out of the Teams Shifts time clock (Microsoft Graph), as the user. Sign-in goes through Windows (WAM):
/// Windows keeps the tokens; Crew remembers which account it was (Settings.TeamsAccount, and MSAL's account cache in
/// LocalState\msal.cache, encrypted for the Windows user) so a restart signs in silently. The clock state is read
/// at start, every few minutes and after each action.
/// </summary>
public sealed class TeamsClock
{
    public static TeamsClock Instance { get; } = new();

    /// <summary>The team's members and their names (time cards carry only ids): a separate token, so a missing
    /// consent for it costs only the names. Needs TeamMember.Read.All (delegated) on the app registration.</summary>
    public static readonly string[] MemberScopes = ["https://graph.microsoft.com/TeamMember.Read.All"];

    /// <summary>The directory's first and last names and addresses (the people dropdowns' "Layla Ham.", matched to
    /// Jira by email): its own token too, so a missing consent costs only those. Needs User.ReadBasic.All (delegated).</summary>
    public static readonly string[] NameScopes = ["https://graph.microsoft.com/User.ReadBasic.All"];

    /// <summary>The user's own Crew folder in their OneDrive (Apps/&lt;app name&gt;, Graph's special "approot"): Crew's
    /// cloud storage, private to each user. Its own token, asked for only from Settings → Microsoft → OneDrive storage
    /// (not in the sign-in window), so a tenant that refuses it costs only the storage, never the sign-in. Needs
    /// Files.ReadWrite.AppFolder (delegated; users may consent to it themselves).</summary>
    public static readonly string[] StorageScopes = ["https://graph.microsoft.com/Files.ReadWrite.AppFolder"];

    /// <summary>Files sent in a Teams chat (<see cref="TeamsChat.ShareAsync"/>): into the user's OneDrive, as Teams does,
    /// then shared with the chat. Files.ReadWrite (delegated; users may consent to it themselves): Graph has no smaller
    /// permission that can share a file. Its own token, asked for only from Allow, the first time a file is sent.</summary>
    public static readonly string[] FileScopes = ["https://graph.microsoft.com/Files.ReadWrite"];

    /// <summary>Teams chats (<see cref="TeamsChat"/>): read, start, rename and add people to chats, mark them read
    /// (Chat.ReadWrite), and send as the user (ChatMessage.Send). Delegated, no admin consent needed. Its own token,
    /// asked for only when chat is first used (not in the sign-in window), so a tenant that refuses it costs only chat.</summary>
    public static readonly string[] ChatScopes =
    [
        "https://graph.microsoft.com/Chat.ReadWrite",
        "https://graph.microsoft.com/ChatMessage.Send",
    ];

    /// <summary>Starting a Teams meeting from a chat (OnlineMeetings.ReadWrite, delegated, no admin consent needed):
    /// its own token too, asked for the first time a meeting is started.</summary>
    public static readonly string[] MeetingScopes = ["https://graph.microsoft.com/OnlineMeetings.ReadWrite"];

    /// <summary>The Teams calendar (<see cref="TeamsCalendar"/>): the user's Outlook calendar, read only (Calendars.Read,
    /// delegated, no admin consent needed). Its own token, asked for when the user first connects the calendar.</summary>
    public static readonly string[] CalendarScopes = ["https://graph.microsoft.com/Calendars.Read"];

    /// <summary>Answering an invitation from the calendar (Calendars.ReadWrite, delegated, no admin consent needed): its
    /// own token too, asked for the first time the user answers one.</summary>
    public static readonly string[] CalendarAnswerScopes = ["https://graph.microsoft.com/Calendars.ReadWrite"];

    /// <summary>
    /// The Crew chat relay's sign-in (<see cref="TeamsChat"/>, Delivery: Relay): a token for a scope Crew's own app
    /// registration exposes (Expose an API → ChatRelay.Listen), which the relay checks against Microsoft's published
    /// keys to know who the socket is. Not a Graph token: it is good only for the relay. Settings.TeamsChatRelayScope
    /// overrides it (another Application ID URI).
    /// </summary>
    public static string[] ChatRelayScopes => [S.TeamsChatRelayScope.Trim() is { Length: > 0 } s ? s : $"api://{ClientId}/ChatRelay.Listen"];

    public static readonly string[] Scopes =
    [
        "https://graph.microsoft.com/User.Read",
        "https://graph.microsoft.com/Team.ReadBasic.All",
        "https://graph.microsoft.com/Schedule.ReadWrite.All",
    ];

    private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private IPublicClientApplication? _app;
    private string? _appKey; // tenant|client the app was built for
    private string? _userId;
    private Timer? _timer;

    /// <summary>The open time card, or null when clocked out (or not read yet).</summary>
    public TimeCard? Card { get; private set; }
    /// <summary>True once the state was read at least once since start.</summary>
    public bool Known { get; private set; }
    public bool Busy { get; private set; }
    public string? Error { get; private set; }
    public event Action? Changed;

    /// <summary>
    /// Your name from your Microsoft account ("First Last"), read once a session and remembered (teams-name.txt), so
    /// it shows at once on the next start; null before the account is connected.
    /// </summary>
    public string? MyName { get; private set; } = ReadName();
    private bool _nameRead;
    private static string NamePath => Path.Combine(Paths.LocalState, "teams-name.txt");
    private static string? ReadName()
    {
        try { return File.Exists(NamePath) && File.ReadAllText(NamePath).Trim() is { Length: > 0 } n ? n : null; }
        catch (IOException) { return null; }
    }
    private void SetName(string? name)
    {
        if (name == MyName) return;
        MyName = name;
        try { if (name is null) File.Delete(NamePath); else File.WriteAllText(NamePath, name); }
        catch (IOException ex) { Log.Write("teams clock: name: " + ex.Message); }
    }

    private static Crew.Core.Settings.CrewSettings S => AppHost.Instance.Settings;

    // Crew's app registration in the company's Microsoft Entra ("Shifts Time Clock"): a public client with the
    // broker redirect URI and the delegated Graph permissions above, admin consent granted. Ids, not secrets.
    // Settings.TeamsTenantId / TeamsClientId override them (e.g. another company's registration).
    public const string DefaultTenantId = "ea36d13d-5fd1-4ef6-aaf9-89432bb3ca56";
    public const string DefaultClientId = "240fe9bc-d3db-43fb-b3d0-8a51bb557876";
    private static string Tenant => S.TeamsTenantId.Length > 0 ? S.TeamsTenantId : DefaultTenantId;
    private static string ClientId => S.TeamsClientId.Length > 0 ? S.TeamsClientId : DefaultClientId;

    // The company's Crew chat relay (server/ChatRelay), Teams chat's default delivery. A temporary address until it
    // moves to a company domain: change it here only. Settings.TeamsChatRelayUrl overrides it; empty means this one.
    public const string DefaultChatRelayUrl = "https://204-216-104-109.sslip.io";
    /// <summary>The team's key-value store (Crew.Core.Kv.KvClient), on the same server as the chat relay.</summary>
    public static readonly string DefaultKvUrl = DefaultChatRelayUrl.Replace("https://", "https://kv.");

    /// <summary>
    /// The chat relay Crew uses: <paramref name="typed"/> (Settings' box, before Save) or else Settings' address, and the
    /// built-in one (<see cref="DefaultChatRelayUrl"/>) when that is empty. Without a trailing slash.
    /// </summary>
    public static string ChatRelayUrl(string? typed = null) =>
        Crew.Core.Settings.ChatDelivery.RelayUrl(typed ?? S.TeamsChatRelayUrl, DefaultChatRelayUrl);

    /// <summary>Set up in Settings: Microsoft account connected and a team picked.</summary>
    public static bool Configured => S.TeamsAccount.Length > 0 && S.TeamsTeamId.Length > 0;

    /// <summary>Reads the state now and then every few minutes.</summary>
    public void Start()
    {
        _timer ??= new Timer(_ => _ = RefreshAsync(), null, TimeSpan.FromSeconds(3), Every);
    }

    private readonly SemaphoreSlim _appLock = new(1, 1);

    /// <summary>
    /// The MSAL app for this registration, with its account cache kept on disk (msal.cache in LocalState, encrypted
    /// for this Windows user with DPAPI). Windows keeps the tokens; without the cache Crew forgets which account
    /// was connected at every restart and the next action asks to sign in again.
    /// </summary>
    private async Task<IPublicClientApplication> AppAsync(string tenant, string clientId)
    {
        var key = tenant + "|" + clientId;
        await _appLock.WaitAsync();
        try
        {
            if (_app is not null && _appKey == key) return _app;
            var app = PublicClientApplicationBuilder.Create(clientId)
                .WithAuthority(AzureCloudInstance.AzurePublic, tenant)
                .WithDefaultRedirectUri()
                .WithParentActivityOrWindow(() => Crew.App.App.MainHwnd)
                .WithBroker(new BrokerOptions(BrokerOptions.OperatingSystems.Windows) { Title = "Crew" })
                .Build();
            try
            {
                var storage = new StorageCreationPropertiesBuilder("msal.cache", Paths.LocalState).Build();
                (await MsalCacheHelper.CreateAsync(storage)).RegisterCache(app.UserTokenCache);
            }
            catch (Exception ex) { Log.Write("teams clock: account cache unavailable, sign-in won't survive a restart: " + ex.Message); }
            _app = app;
            _appKey = key;
            _userId = null;
            _teams = null;
        _members.Clear();
        _people = null;
            return app;
        }
        finally { _appLock.Release(); }
    }

    /// <summary>The Windows sign-in window: returns the account (e.g. name@company.com) once signed in.</summary>
    /// <param name="loginHint">The account to sign in again (skips the account picker); null to pick one.</param>
    public async Task<string> SignInAsync(string? loginHint = null)
    {
        var app = await AppAsync(Tenant, ClientId);
        var ask = app.AcquireTokenInteractive(Scopes).WithExtraScopesToConsent([.. MemberScopes, .. NameScopes]); // names consented in the same window
        ask = string.IsNullOrEmpty(loginHint) ? ask.WithPrompt(Prompt.SelectAccount) : ask.WithLoginHint(loginHint);
        var result = await ask.ExecuteAsync();
        _userId = null;
        _teams = null;
        _members.Clear();
        _people = null;
        NeedsSignIn = false;
        return result.Account.Username;
    }

    /// <summary>True when Windows no longer gives Crew a token silently: the next click signs in instead.</summary>
    public bool NeedsSignIn { get; private set; }

    /// <summary>
    /// The top bar's click while signed out: Microsoft's sign-in window right away (for the connected account), then
    /// the clock as it is; when <paramref name="thenClockIn"/> and still out, clocks in.
    /// </summary>
    public async Task SignInAgainAsync(bool thenClockIn)
    {
        if (Busy) return;
        Busy = true;
        Error = null;
        Changed?.Invoke();
        try
        {
            var account = await SignInAsync(S.TeamsAccount);
            if (!account.Equals(S.TeamsAccount, StringComparison.OrdinalIgnoreCase))
            {
                // Signed in as someone else: that account is the connected one now.
                S.TeamsAccount = account;
                var saved = AppHost.Instance.SettingsStore.Load();
                saved.TeamsAccount = account;
                AppHost.Instance.SettingsStore.Save(saved);
            }
        }
        catch (MsalException ex)
        {
            Error = ex.ErrorCode == MsalError.AuthenticationCanceledError ? "Sign-in cancelled." : "Couldn't sign in: " + ex.Message;
            Log.Write("teams clock: sign in again: " + Describe(ex));
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
        if (NeedsSignIn) return;
        await RefreshAsync();
        if (thenClockIn && Known && Card is null && Error is null) await ClockInAsync();
    }

    /// <summary>
    /// First connect, from the top bar: Microsoft's sign-in window, then the account and team are saved straight away
    /// (no Settings, no Save) so Crew never asks again. Returns the user's teams; with one team (or the one picked
    /// before) it's chosen here, otherwise the caller asks which and calls <see cref="ChooseTeam"/>.
    /// </summary>
    public async Task<IReadOnlyList<TeamInfo>> ConnectAsync()
    {
        if (Busy) return [];
        Busy = true;
        Error = null;
        Changed?.Invoke();
        IReadOnlyList<TeamInfo> teams = [];
        TeamInfo? keep = null;
        try
        {
            var account = await SignInAsync();
            teams = await Client(account).TeamsAsync(CancellationToken.None);
            keep = teams.FirstOrDefault(t => t.Id == S.TeamsTeamId) ?? (teams.Count == 1 ? teams[0] : null);
            SaveConnection(account, keep);
            if (teams.Count == 0) Error = "Signed in, but you're in no Teams team.";
        }
        catch (MsalException ex)
        {
            Error = ex.ErrorCode == MsalError.AuthenticationCanceledError ? "Sign-in cancelled." : "Couldn't sign in: " + ex.Message;
            Log.Write("teams clock: connect: " + Describe(ex));
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Log.Write("teams clock: connect: " + ex.Message);
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
        if (keep is not null) await RefreshAsync();
        return teams;
    }

    /// <summary>The team picked after connecting: saved, then the clock is read.</summary>
    public void ChooseTeam(TeamInfo team)
    {
        SaveConnection(S.TeamsAccount, team);
        _ = RefreshAsync();
    }

    /// <summary>The connected account and team, written to disk and into the live settings at once.</summary>
    private void SaveConnection(string account, TeamInfo? team)
    {
        var store = AppHost.Instance.SettingsStore;
        var saved = store.Load();
        foreach (var x in new[] { saved, S })
        {
            x.TeamsAccount = account;
            if (team is null) continue;
            x.TeamsTeamId = team.Id;
            x.TeamsTeamName = team.Name;
        }
        store.Save(saved);
        _userId = null;
        _teams = null;
        Card = _server = null;
        Known = false;
        NeedsSignIn = false;
        Changed?.Invoke();
        TeamsChat.Instance.Follow(); // the chat relay (the default delivery) for the account just connected: silent
    }

    /// <summary>Disconnect: Crew forgets the account (Windows keeps the account itself), and the clock state.</summary>
    public async Task SignOutAsync()
    {
        await TeamsChat.Instance.ForgetRelayAsync(); // the chat subscription ends while there is still a token for it
        try
        {
            var app = await AppAsync(Tenant, ClientId);
            foreach (var account in await app.GetAccountsAsync()) await app.RemoveAsync(account);
        }
        catch (Exception ex) { Log.Write("teams disconnect: " + ex.Message); }
        TeamsChat.Instance.Reset();
        ChatNotifications.Reset("Microsoft disconnected"); // their Reply would go nowhere now
        TeamsCalendar.Instance.Reset();
        _userId = null;
        _nameRead = false;
        SetName(null);
        _teams = null;
        _members.Clear();
        _people = null;
        Card = _server = null;
        Known = false;
        Error = null;
        Changed?.Invoke();
    }

    private static readonly AsyncLocal<bool> NoWindow = new();

    /// <summary>
    /// Runs something the phone asked for: whatever it does, Microsoft's window never opens (nobody is at this PC to
    /// answer it). A permission that was never given fails instead.
    /// </summary>
    public static async Task<T> WithoutWindowAsync<T>(Func<Task<T>> work)
    {
        NoWindow.Value = true; // this call and what it awaits; it ends with this method
        return await work();
    }

    /// <summary>A token without a window when Windows still has the sign-in; the window only when <paramref name="interactive"/>.</summary>
    private async Task<string> TokenAsync(string tenant, string clientId, string account, bool interactive, CancellationToken ct, string[]? scopes = null)
    {
#if CREW_TEST
        if (JointTest.On) return "test"; // a stand-in on this PC answers
#endif
        scopes ??= Scopes;
        var app = await AppAsync(tenant, clientId);
        var accounts = await app.GetAccountsAsync();
        var known = accounts.FirstOrDefault(a => a.Username.Equals(account, StringComparison.OrdinalIgnoreCase));
        try
        {
            // The connected account, by object or by name: never Windows' default account, which may be a personal
            // or another work account that this company's app registration refuses ("WAM Error").
            var silent = known is not null ? app.AcquireTokenSilent(scopes, known)
                : account.Length > 0 ? app.AcquireTokenSilent(scopes, account)
                : throw new MsalUiRequiredException("no_account", "No Microsoft account connected.");
            return (await silent.ExecuteAsync(ct)).AccessToken;
        }
        catch (MsalException ex) when (interactive && !NoWindow.Value)
        {
            Log.Write($"teams clock: silent sign-in failed, asking: {Describe(ex)}");
            var again = app.AcquireTokenInteractive(scopes);
            if (account.Length > 0) again = again.WithLoginHint(account);
            return (await again.ExecuteAsync(ct)).AccessToken;
        }
    }

    /// <summary>A Graph client for the saved account (or the one just connected in Settings, before Save).</summary>
    public ShiftsClient Client(string? account = null, bool interactive = false) =>
        new(_http,
            ct => TokenAsync(Tenant, ClientId, account ?? S.TeamsAccount, interactive, ct),
            ct => TokenAsync(Tenant, ClientId, account ?? S.TeamsAccount, false, ct, MemberScopes),
            ct => TokenAsync(Tenant, ClientId, account ?? S.TeamsAccount, false, ct, NameScopes));

    /// <summary>A Graph client on another of Crew's tokens, for a widget's crew.microsoft {scope}: "chat" (Teams chats,
    /// <see cref="ChatScopes"/>) or "files" (the user's Crew folder in OneDrive, <see cref="StorageScopes"/>). Either
    /// opens Microsoft's window the first time, for the user's one-time consent. Anything else: <see cref="Client"/>.</summary>
    public ShiftsClient ClientFor(string? scope) => scope switch
    {
        "chat" => new(_http, ct => ChatTokenAsync(true, ct)),
        "files" => new(_http, ct => StorageTokenAsync(true, ct)),
        _ => Client(),
    };

    // Cloud storage moves files of many MB: its own client, with time for a 10 MB piece on a slow line.
    private readonly HttpClient _cloudHttp = new() { Timeout = TimeSpan.FromMinutes(5) };

    /// <summary>
    /// Crew's cloud storage (the user's Crew folder in OneDrive) for the connected account, silently: a call fails
    /// with what to do in Settings when no account is connected or OneDrive storage isn't allowed yet.
    /// </summary>
    public Crew.Core.Cloud.CloudStorage Cloud() => new(_cloudHttp, async ct =>
    {
        if (S.TeamsAccount.Length == 0) throw new InvalidOperationException("Connect a Microsoft account in Crew's Settings → Microsoft first.");
        try { return await StorageTokenAsync(false, ct); }
        catch (MsalException ex)
        {
            Log.Write("cloud storage: " + Describe(ex));
            throw new InvalidOperationException("Allow OneDrive storage in Crew's Settings → Microsoft first.");
        }
    });

    /// <summary>A token for the user's Crew folder in OneDrive (<see cref="StorageScopes"/>). Silent; with
    /// <paramref name="interactive"/>, Microsoft's window when it isn't allowed yet (the user's one-time consent).</summary>
    public Task<string> StorageTokenAsync(bool interactive, CancellationToken ct, string? account = null) =>
        TokenAsync(Tenant, ClientId, account ?? S.TeamsAccount, interactive, ct, StorageScopes);

    /// <summary>A token for Teams chats (<see cref="ChatScopes"/>). Silent; with <paramref name="interactive"/>,
    /// Microsoft's window when chat isn't allowed yet (the user's one-time consent).</summary>
    public Task<string> ChatTokenAsync(bool interactive, CancellationToken ct) =>
        TokenAsync(Tenant, ClientId, S.TeamsAccount, interactive, ct, ChatScopes);

    /// <summary>A token for sending files in chats (<see cref="FileScopes"/>). Silent; with <paramref name="interactive"/>,
    /// Microsoft's window when it isn't allowed yet.</summary>
    public Task<string> FileTokenAsync(bool interactive, CancellationToken ct) =>
        TokenAsync(Tenant, ClientId, S.TeamsAccount, interactive, ct, FileScopes);

    /// <summary>A token for the Crew chat relay (<see cref="ChatRelayScopes"/>). Silent; with <paramref name="interactive"/>,
    /// Microsoft's window when it isn't allowed yet (Settings → Microsoft → Teams chat → Test).</summary>
    public Task<string> ChatRelayTokenAsync(bool interactive, CancellationToken ct) =>
        TokenAsync(Tenant, ClientId, S.TeamsAccount, interactive, ct, ChatRelayScopes);

    /// <summary>A token for starting meetings (<see cref="MeetingScopes"/>), asked for the first time one is started.</summary>
    public Task<string> MeetingTokenAsync(bool interactive, CancellationToken ct) =>
        TokenAsync(Tenant, ClientId, S.TeamsAccount, interactive, ct, MeetingScopes);

    /// <summary>A token for reading the calendar (<see cref="CalendarScopes"/>). Silent; with <paramref name="interactive"/>,
    /// Microsoft's window when it isn't allowed yet (the calendar's Connect).</summary>
    public Task<string> CalendarTokenAsync(bool interactive, CancellationToken ct) =>
        TokenAsync(Tenant, ClientId, S.TeamsAccount, interactive, ct, CalendarScopes);

    /// <summary>A token for answering invitations (<see cref="CalendarAnswerScopes"/>), asked for the first time the user answers one.</summary>
    public Task<string> CalendarAnswerTokenAsync(bool interactive, CancellationToken ct) =>
        TokenAsync(Tenant, ClientId, S.TeamsAccount, interactive, ct, CalendarAnswerScopes);

    /// <summary>The Microsoft Entra tenant Crew signs in to (Settings override, else Crew's own).</summary>
    public static string TenantId => Tenant;

    /// <summary>A Microsoft account is connected (Settings → Microsoft): chat needs nothing more than that.</summary>
    public static bool Connected => S.TeamsAccount.Length > 0;

    /// <summary>The signed-in user's Graph id (User.Read, the clock's own token), read once.</summary>
    public async Task<string> MyIdAsync(CancellationToken ct) => _userId ??= await Client().MeAsync(ct);

    /// <summary>
    /// Whether Crew can use the user's OneDrive folder: reads it (Graph makes it on the first read). Returns the folder's
    /// path in OneDrive (e.g. "Apps/Crew") when it can, else null with the reason. With <paramref name="interactive"/>,
    /// asks for the permission first when it's missing. Error is null when it's only not allowed yet (a silent check).
    /// </summary>
    /// <param name="account">The account just connected in Settings (before Save); the saved one when null.</param>
    public async Task<(string? Folder, string? Error)> StorageCheckAsync(bool interactive, CancellationToken ct, string? account = null)
    {
        account ??= S.TeamsAccount;
        if (account.Length == 0) return (null, "Connect your Microsoft account first.");
        try
        {
            var graph = new ShiftsClient(_http, c => StorageTokenAsync(interactive, c, account));
            var (status, body) = await graph.RawAsync("GET", "/v1.0/me/drive/special/approot?$select=name,parentReference", null, ct);
            if (status is < 200 or >= 300) return (null, StorageError(status, body));
            using var json = System.Text.Json.JsonDocument.Parse(body);
            var root = json.RootElement;
            var name = root.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            // parentReference.path is "/drive/root:/Apps": shown as "Apps/Crew".
            var parent = root.TryGetProperty("parentReference", out var pr) && pr.TryGetProperty("path", out var pp) ? pp.GetString() ?? "" : "";
            var at = parent.IndexOf(':');
            parent = (at >= 0 ? parent[(at + 1)..] : "").Trim('/');
            return (parent.Length > 0 ? parent + "/" + name : name, null);
        }
        catch (MsalException ex)
        {
            Log.Write("onedrive storage: " + Describe(ex));
            return (null, ex.ErrorCode == MsalError.AuthenticationCanceledError ? "Cancelled."
                : interactive ? "Microsoft didn't allow it: " + ex.Message : null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Log.Write("onedrive storage: " + ex.Message);
            return (null, "Couldn't reach OneDrive: " + ex.Message);
        }
    }

    /// <summary>Graph's answer to the folder read, in plain words.</summary>
    private static string StorageError(int status, string body)
    {
        Log.Write($"onedrive storage: {status} {body}");
        return status switch
        {
            401 or 403 => "OneDrive refused Crew's folder. Your organisation may need to allow Files.ReadWrite.AppFolder for Crew.",
            404 => "This account has no OneDrive (it may not be set up yet, or your plan doesn't include it).",
            _ => $"OneDrive answered {status}.",
        };
    }

    private (IReadOnlyList<TeamsPerson> List, string Team, DateTime At)? _people;
    private bool _namesWarned;

    /// <summary>
    /// The picked team's people with the directory's first and last names, read once an hour (for the people
    /// dropdowns). Without the names consent, the members' own names and emails. Null when Teams isn't connected or
    /// the members can't be read.
    /// </summary>
    public async Task<IReadOnlyList<TeamsPerson>?> PeopleAsync(CancellationToken ct)
    {
        if (!Configured) return null;
        var team = S.TeamsTeamId;
        if (_people is { } had && had.Team == team && DateTime.Now - had.At < TimeSpan.FromHours(1)) return had.List;
        var client = Client();
        var members = await MembersAsync(client, team);
        if (members.Count == 0) return null;
        IReadOnlyList<TeamsPerson> people;
        try
        {
            people = await client.PeopleAsync(members, ct);
            _namesWarned = false;
        }
        catch (Exception ex) when (ex is ShiftsException or MsalException)
        {
            if (!_namesWarned) Log.Write("teams names: first and last names unavailable, needs User.ReadBasic.All (sign in again in Settings → Microsoft account): " + Describe(ex));
            _namesWarned = true;
            people = members.GroupBy(m => m.UserId)
                .Select(g => new TeamsPerson(g.Key, g.First().Name, g.First().Email is { } e ? [e] : []))
                .ToList();
        }
        _people = (people, team, DateTime.Now);
        return people;
    }

    /// <summary>Each team's members (names and roster), read once an hour.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (IReadOnlyList<Member> List, DateTime At)> _members = new(); // timer, clicks and reports all read it
    private bool _membersWarned;

    /// <summary>The user's teams (for finding an open card outside the picked team), read once per session.</summary>
    private IReadOnlyList<TeamInfo>? _teams;

    /// <summary>The open card in any of the user's teams, the picked team first.</summary>
    private async Task<TimeCard?> FindOpenAsync(ShiftsClient client)
    {
        if (!_nameRead)
        {
            var me = await client.ProfileAsync(CancellationToken.None);
            _userId = me.Id;
            _nameRead = true;
            if (me.Name.Length > 0) SetName(me.Name);
        }
        _userId ??= await client.MeAsync(CancellationToken.None);
        try { _teams ??= await client.TeamsAsync(CancellationToken.None); }
        catch (ShiftsException ex) { Log.Write("teams clock: teams list: " + ex.Message); }
        var order = new[] { S.TeamsTeamId }.Concat((_teams ?? []).Select(t => t.Id));
        return await client.FindOpenAsync(order, _userId, CancellationToken.None);
    }

    private string TeamName(string teamId) =>
        _teams?.FirstOrDefault(t => t.Id == teamId)?.Name ?? (teamId == S.TeamsTeamId ? S.TeamsTeamName : "another team");

    /// <summary>The team a card belongs to (older cards carry none: the picked team).</summary>
    private static string TeamOf(TimeCard card) => card.TeamId.Length > 0 ? card.TeamId : S.TeamsTeamId;

    /// <summary>Teammates on the clock today (in, on a break, out), without the user; empty when Teams won't show them.</summary>
    public IReadOnlyList<TeamClock> Team { get; private set; } = [];

    /// <summary>Today's time worked: every session of the day, breaks left out, counting up while clocked in.</summary>
    public TimeSpan TodayWorked(DateTimeOffset now) => _day.At(Card, now);
    private readonly DayTotal _day = new(TimeZoneInfo.Local);
    private bool _dayWarned;
    /// <summary>The team <see cref="Team"/> is for: the one the user is clocked in on, else the picked one.</summary>
    public string TeamTitle => TeamName(Card is { } c ? TeamOf(c) : S.TeamsTeamId);

    public async Task RefreshAsync()
    {
        if (!Configured || Busy || Pending) return;
        var writes = Volatile.Read(ref _writes);
        try
        {
            var client = Client();
            var found = await FindOpenAsync(client);
            // A click happened meanwhile (still writing, or already done): its write decides, this read may be older.
            if (Pending || Volatile.Read(ref _writes) != writes) return;
            Card = _server = found;
            Known = true;
            Error = null;
            NeedsSignIn = false;
            await LoadTeamAsync(client);
            await LoadDayAsync(client);
        }
        catch (Exception ex)
        {
            NeedsSignIn = ex is MsalException;
            Error = NeedsSignIn ? "Signed out of Microsoft. Click to sign in." : ex.Message;
            Log.Write("teams clock: " + Describe(ex));
        }
        Changed?.Invoke();
    }

    /// <summary>The team's members, from the hour-old copy when there is one; none when Teams refuses (no consent).</summary>
    private async Task<IReadOnlyList<Member>> MembersAsync(ShiftsClient client, string team)
    {
        if (_members.TryGetValue(team, out var had) && DateTime.Now - had.At < TimeSpan.FromHours(1)) return had.List;
        try
        {
            var list = await client.MembersAsync(team, CancellationToken.None);
            _members[team] = (list, DateTime.Now);
            _membersWarned = false;
            return list;
        }
        catch (Exception ex) when (ex is ShiftsException or MsalException)
        {
            if (!_membersWarned)
            {
                _membersWarned = true;
                Log.Write("teams clock: team members (names) unavailable, needs TeamMember.Read.All with admin consent: " + Describe(ex));
            }
            return had.List ?? [];
        }
    }

    /// <summary>Reads who's in today on the user's team. A refusal (not allowed to see the team's cards) leaves it empty.</summary>
    private async Task LoadTeamAsync(ShiftsClient client)
    {
        try
        {
            _userId ??= await client.MeAsync(CancellationToken.None);
            var team = Card is { } c ? TeamOf(c) : S.TeamsTeamId;
            var today = new DateTimeOffset(DateTime.Today);
            var cards = await client.TeamTodayAsync(team, today, _userId, CancellationToken.None);
            var now = ShiftsClient.WithRoster(cards, await MembersAsync(client, team), _userId);
            Alert(team, now);
            Team = now;
            PeopleNames.RefreshSoon(); // the people dropdowns' Teams names, once an hour
        }
        catch (ShiftsException ex)
        {
            Team = [];
            Log.Write("teams clock: team list: " + ex.Message);
        }
    }

    // The attendance bell: each read of the team is compared with the last read of the same team on the same day (a
    // new day, another team or a failed read starts over, so they never look like everyone clocking in or out).
    private (string Team, DateTime Day)? _alertBase;

    private void Alert(string team, IReadOnlyList<TeamClock> now)
    {
        var comparable = _alertBase == (team, DateTime.Today) && Team.Count > 0;
        _alertBase = (team, DateTime.Today);
        if (!comparable || !S.TeamClockAlerts) return;
        var changes = ClockAlerts.Changes(Team, now);
        if (changes.Count == 0) return;
        var (title, body) = ClockAlerts.Notification(changes);
        Toasts.ShowQuiet(title, body);
    }

    /// <summary>Reads today's total from Teams (all of the user's cards today); on a refusal the local count carries on.</summary>
    private async Task LoadDayAsync(ShiftsClient client)
    {
        try
        {
            _userId ??= await client.MeAsync(CancellationToken.None);
            var now = DateTimeOffset.Now;
            var teams = new[] { S.TeamsTeamId, Card is { } c ? TeamOf(c) : "" };
            // Local midnight with its own offset (now - now.TimeOfDay kept today's offset, an hour off on a DST change day).
            var worked = await client.MyDayAsync(teams, _userId, new DateTimeOffset(DateTime.Today), now, CancellationToken.None);
            if (worked is { } w && !Pending) _day.Set(w, now);
            _dayWarned = false;
        }
        catch (ShiftsException ex)
        {
            if (!_dayWarned) Log.Write("teams clock: today's hours: " + ex.Message);
            _dayWarned = true;
        }
    }

    /// <summary>
    /// For the month report: each Jira person's time on the picked team's clock that month, matched by name to the
    /// team's members. A person missing from the result wasn't found on the team; null when Teams isn't connected.
    /// </summary>
    public async Task<Dictionary<string, WorkTime>?> MonthWorkAsync(int year, int month, IEnumerable<(string AccountId, string Name)> people, CancellationToken ct)
    {
        if (!Configured) return null;
        var client = Client();
        // Both ends are local midnights with their own offsets (the month can cross a DST change).
        var first = new DateTime(year, month, 1);
        var from = new DateTimeOffset(first);
        var to = new DateTimeOffset(first.AddMonths(1));
        var work = await client.WorkAsync(S.TeamsTeamId, from, to, DateTimeOffset.Now, ct);
        var members = await MembersAsync(client, S.TeamsTeamId);
        var result = new Dictionary<string, WorkTime>();
        foreach (var (id, name) in people)
            if (WorkHours.Match(name, members) is { } user)
                result[id] = work.FirstOrDefault(w => w.UserId == user) ?? new WorkTime(user, TimeSpan.Zero, 0);
        Log.Write($"report hours: {result.Count} of {people.Count()} people matched on the Teams team, {work.Count} with time clocked");
        return result;
    }

    /// <summary>For the log: MSAL's error code and type with the message (a bare "WAM Error" says nothing).</summary>
    private static string Describe(Exception ex) => ex switch
    {
        MsalServiceException s => $"{s.GetType().Name} {s.ErrorCode} (status {s.StatusCode}): {s.Message}",
        MsalException m => $"{m.GetType().Name} {m.ErrorCode}: {m.Message}",
        _ => ex.Message,
    };

    // Clock in / out are optimistic: the chip changes on the click (Card), Teams is told in the background, one write
    // at a time in click order. _server is what Teams last confirmed; a refusal puts Card back to it, with a toast.
    private TimeCard? _server;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _pending;
    private int _writes; // every write ever started: a refresh that saw it change throws its read away

    /// <summary>True while a clock write waits for Teams (the chip already shows the result).</summary>
    public bool Pending => _pending > 0;

    /// <summary>
    /// Clocks in on the picked team: shown at once, sent in the background. When Teams says the user is already in
    /// (from the Teams app, or on another team's schedule), Crew shows that open card instead of an error.
    /// </summary>
    public Task ClockInAsync()
    {
        if (Card is not null) return Task.CompletedTask;
        _day.Roll(Card, DateTimeOffset.Now);
        var place = Place;
        Card = new TimeCard("", DateTimeOffset.Now, false, null, S.TeamsTeamId, place);
        return Write(async c =>
        {
            if (_server is not null) return; // still in on Teams (a clock-out before this one failed)
            try
            {
                _server = await c.ClockInAsync(S.TeamsTeamId, CancellationToken.None, place);
            }
            catch (ShiftsException ex) when (ex.AlreadyClockedIn)
            {
                _server = await FindOpenAsync(c) ?? throw new ShiftsException(ex.Status,
                    "Teams says you're already clocked in, but Crew can't see that time card. Clock out in the Teams Shifts app, then try again.", ex.Code);
                var team = TeamName(TeamOf(_server));
                Log.Write($"teams clock: already in on {team} since {_server.ClockedInAt:O}");
                Toasts.Keep("Teams clock", $"You were already clocked in on {team} since {_server.ClockedInAt.ToLocalTime():HH:mm}.", null);
            }
        });
    }

    /// <summary>Clocks out: shown at once, sent in the background.</summary>
    public Task ClockOutAsync()
    {
        if (Card is null) return Task.CompletedTask;
        _day.Roll(Card, DateTimeOffset.Now);
        Card = null;
        return Write(async c =>
        {
            if (_server is not { } card) return;
            var team = TeamOf(card);
            // Teams clocks out only from "clocked in": a break has to end first ("must first clock in" otherwise).
            if (card.OnBreak) await c.EndBreakAsync(team, card.Id, CancellationToken.None);
            try
            {
                await c.ClockOutAsync(team, card.Id, CancellationToken.None);
            }
            catch (ShiftsException ex) when (ex.Code == "TimeClockStateInvalid" && !card.OnBreak)
            {
                // Crew thought there was no break (taken in the Teams app, say): end it, then clock out.
                await c.EndBreakAsync(team, card.Id, CancellationToken.None);
                await c.ClockOutAsync(team, card.Id, CancellationToken.None);
            }
            _server = null;
        });
    }

    /// <summary>Where Clock in says you work today (Office or Remote): the last one picked, sent as the clock-in's note.</summary>
    public string Place => ClockPlace.Normal(S.TeamsClockPlace);

    /// <summary>Picks where the next clock-in says you work (Clock in's chevron); remembered.</summary>
    public void SetPlace(string place)
    {
        place = ClockPlace.Normal(place);
        var store = AppHost.Instance.SettingsStore;
        var saved = store.Load();
        saved.TeamsClockPlace = S.TeamsClockPlace = place;
        store.Save(saved);
        Log.Write("teams clock: clock in at " + place);
        Changed?.Invoke();
    }

    private (string Team, IReadOnlyList<TimeOffReason> List)? _reasons;

    /// <summary>The picked team's time off reasons (asked once per team; the list rarely changes).</summary>
    public async Task<IReadOnlyList<TimeOffReason>> TimeOffReasonsAsync()
    {
        var team = S.TeamsTeamId;
        if (_reasons is { } known && known.Team == team) return known.List;
        var list = await InTime("time off reasons", ct => Client(interactive: true).TimeOffReasonsAsync(team, ct));
        _reasons = (team, list);
        return list;
    }

    /// <summary>How long a time off call may take, the sign-in included.</summary>
    private static readonly TimeSpan TimeOffLimit = TimeSpan.FromSeconds(45);

    /// <summary>
    /// A time off call with a time limit. Windows' sign-in can wait without ever showing a window, so the form stayed
    /// greyed out for good; the limit ends that with a message. The token is cancelled at the limit, and the call is
    /// let go two seconds later if the sign-in ignores it.
    /// </summary>
    private static async Task<T> InTime<T>(string what, Func<CancellationToken, Task<T>> run)
    {
        using var cts = new CancellationTokenSource(TimeOffLimit);
        var started = DateTime.UtcNow;
        var work = run(cts.Token);
        if (await Task.WhenAny(work, Task.Delay(TimeOffLimit + TimeSpan.FromSeconds(2))) != work || cts.IsCancellationRequested && !work.IsCompletedSuccessfully)
        {
            _ = work.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // a late failure isn't unobserved
            Log.Write($"teams clock: {what}: no answer in {(int)TimeOffLimit.TotalSeconds} s (sign-in or Teams)");
            throw new TimeoutException($"Teams didn't answer in {(int)TimeOffLimit.TotalSeconds} s. Try again, or sign in again in Settings → Microsoft account.");
        }
        var result = await work;
        Log.Write($"timing: teams clock {what} in {(int)(DateTime.UtcNow - started).TotalMilliseconds} ms");
        return result;
    }

    /// <summary>
    /// Asks the picked team's managers for whole days off (first to last, both included). Teams files it as pending,
    /// as one made in the Shifts app; throws with Teams' reason when it refuses.
    /// </summary>
    public async Task RequestTimeOffAsync(TimeOffReason reason, DateOnly first, DateOnly last, string? note)
    {
        Log.Write($"teams clock: time off: sending ({reason.Name}, {first:yyyy-MM-dd} to {last:yyyy-MM-dd})");
        var client = Client(interactive: true);
        var (start, end) = ShiftsClient.WholeDays(first, last, TimeZoneInfo.Local);
        await InTime("time off request", async ct =>
        {
            _userId ??= await client.MeAsync(ct);
            await client.RequestTimeOffAsync(S.TeamsTeamId, _userId, reason.Id, start, end, note, ct);
            return true;
        });
        Log.Write($"teams clock: time off requested ({reason.Name}, {first:yyyy-MM-dd} to {last:yyyy-MM-dd})");
    }

    /// <summary>Starts a break, or ends the one that is open (shown at once too).</summary>
    public Task BreakAsync()
    {
        if (Card is not { } shown) return Task.CompletedTask;
        var start = !shown.OnBreak;
        _day.Roll(Card, DateTimeOffset.Now);
        Card = shown with { OnBreak = start, BreakSince = start ? DateTimeOffset.Now : null };
        return Write(async c =>
        {
            if (_server is not { } card) return;
            var team = TeamOf(card);
            if (start) await c.StartBreakAsync(team, card.Id, CancellationToken.None);
            else await c.EndBreakAsync(team, card.Id, CancellationToken.None);
            _userId ??= await c.MeAsync(CancellationToken.None);
            _server = await c.CurrentAsync(team, _userId, CancellationToken.None) ?? card with { OnBreak = start };
        });
    }

    /// <summary>
    /// Runs one clock write after the ones before it. When the last one finishes the chip shows what Teams confirmed
    /// (the real card, with its real start time); a failure shows it too, so the chip flips back, and a toast says why.
    /// </summary>
    private async Task Write(Func<ShiftsClient, Task> action)
    {
        Interlocked.Increment(ref _writes);
        Interlocked.Increment(ref _pending);
        Error = null;
        Changed?.Invoke();
        await _gate.WaitAsync();
        var client = Client(interactive: true);
        try
        {
            await action(client);
            Known = true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Log.Write("teams clock: " + Describe(ex));
            Toasts.Keep("Teams clock", ex.Message, null);
            Card = _server; // undo what the click showed
        }
        finally
        {
            var last = Interlocked.Decrement(ref _pending) == 0;
            if (last && Error is null) Card = _server;
            _gate.Release();
            Changed?.Invoke();
        }
        if (Pending) return;
        try { await LoadTeamAsync(client); await LoadDayAsync(client); }
        catch (Exception ex) { Log.Write("teams clock: team after write: " + ex.Message); }
        Changed?.Invoke();
    }
}
