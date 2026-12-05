using Crew.Core.Api;

namespace Crew.App.Services;

/// <summary>Runs Crew's local HTTP API according to settings (ApiEnabled, ApiPort).</summary>
public static class LocalApi
{
    private static readonly object Gate = new();
    private static ApiServer? _server;
    private static int _port;
    private static string? _key;

    private const string McpKeyName = "Crew/Mcp";

    /// <summary>
    /// The --mcp-config file that gives an agent Crew's tools (CrewMcp at /mcp, with the key), while the API runs;
    /// null when it's off. In LocalState, which only this user can read.
    /// </summary>
    public static string? McpConfigFile { get; private set; }

    /// <summary>"Running on http://127.0.0.1:4792", "Off", or why it couldn't start.</summary>
    public static string Status { get; private set; } = "Off";

    public static void Apply()
    {
        var s = AppHost.Instance.Settings;
        lock (Gate)
        {
            if (s.ApiEnabled && _server != null && _port == s.ApiPort) return;
            StopLocked();
            if (!s.ApiEnabled) { Status = "Off"; return; }
            try
            {
                var api = new CrewApi(AppHost.Instance, TimeProvider.System);
                var key = McpKey();
                _server = ApiServer.Start(api, s.ApiPort, new CrewMcp(AppHost.Instance, api), key);
                _port = s.ApiPort;
                _key = key;
                McpConfigFile = WriteMcpConfig(s.ApiPort, key);
                ForgetGoneTerminals();
                Status = $"Running on http://127.0.0.1:{s.ApiPort}";
            }
            catch (Exception ex)
            {
                Status = $"Could not start on port {s.ApiPort}: {ex.Message}";
                Log.Error("local API", ex);
            }
        }
    }

    public static void Stop()
    {
        lock (Gate) StopLocked();
    }

    /// <summary>Made once (32 random bytes) and kept in Credential Locker; agents get it only through the config file.</summary>
    private static string McpKey()
    {
        var secrets = AppHost.Instance.Secrets;
        if (secrets.Get(McpKeyName) is { Length: > 0 } key) return key;
        key = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        secrets.Set(McpKeyName, key);
        return key;
    }

    /// <summary>
    /// The --mcp-config for one Crew terminal: Crew's tools, and the terminal's id in every request
    /// (X-Crew-Terminal), so a diff its agent opens shows over that terminal. Null while the API is off. Deleted when
    /// the terminal goes (<see cref="ForgetTerminal"/>).
    /// </summary>
    public static string? McpConfigFor(string terminal)
    {
        lock (Gate) return _server is null || _key is null ? null : WriteMcpConfig(_port, _key, terminal);
    }

    public static void ForgetTerminal(string terminal)
    {
        try { File.Delete(TerminalConfig(terminal)); }
        catch (Exception ex) { Log.Write($"agent tools config {terminal}: {ex.Message}"); }
    }

    private static string TerminalConfig(string terminal) => Path.Combine(Paths.LocalState, $"crew-mcp-{terminal}.json");

    /// <summary>Terminals' configs left from an earlier run (Crew quit while they were open): their terminals are gone.</summary>
    private static void ForgetGoneTerminals()
    {
        try
        {
            var live = Terminals.All.Select(t => t.Id).ToHashSet();
            foreach (var file in Directory.EnumerateFiles(Paths.LocalState, "crew-mcp-*.json"))
                if (!live.Contains(Path.GetFileNameWithoutExtension(file)["crew-mcp-".Length..])) File.Delete(file);
        }
        catch (Exception ex) { Log.Write("agent tools configs: " + ex.Message); }
    }

    private static string? WriteMcpConfig(int port, string key, string? terminal = null)
    {
        try
        {
            var file = terminal is null ? Path.Combine(Paths.LocalState, "crew-mcp.json") : TerminalConfig(terminal);
            var headers = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key };
            if (terminal is not null) headers[ApiServer.TerminalHeader] = terminal;
            var config = new { mcpServers = new { crew = new { type = "http", url = $"http://127.0.0.1:{port}/mcp", headers } } };
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(config));
            return file;
        }
        catch (Exception ex)
        {
            Log.Error("agent tools config", ex);
            return null;
        }
    }

    private static void StopLocked()
    {
        McpConfigFile = null;
        _key = null;
        if (_server is not { } server) return;
        _server = null; // first, so a second Stop (quitting twice) finds nothing to stop
        try { server.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        catch (Exception ex) { Log.Error("local API stop", ex); }
    }
}
