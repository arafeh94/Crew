using Crew.Core.Api;

namespace Crew.Core.Ai;

/// <summary>
/// Crew's own tools as a request brings them to Relay ("mcp_servers"): the entry point of Crew's local API, a few tools
/// that find and run the rest when asked, so those cost nothing until they're used. Two servers, and Relay gives a run one of them by
/// the mode it really has: "crew" where it may work, "crew_read" (only the tools that read) in a read-only mode.
/// </summary>
public sealed record OwnTools(int Port, string Key)
{
    public Dictionary<string, object> Servers() => new()
    {
        ["crew"] = Server("/mcp/entry", ["ask", "auto", "allow"], Harmless),
        ["crew_read"] = Server("/mcp/entry/read", ["readonly"], CrewMcp.EntryToolNames),
    };

    /// <summary>What a run that may work uses without asking: finding tools, and those that only read. Over the others, which
    /// change and delete issues, and over crew_call_tool, which reaches them, the mode decides as over any tool.</summary>
    private static readonly string[] Harmless = ["crew_find_tools", "crew_describe_tool", .. CrewMcp.DirectTools.Where(CrewMcp.ReadTools.Contains)];

    /// <param name="allow">The tools that run without asking. A read-only mode refuses any other.</param>
    private Dictionary<string, object> Server(string path, string[] modes, IReadOnlyList<string> allow) => new()
    {
        ["url"] = $"http://127.0.0.1:{Port}{path}",
        ["headers"] = new Dictionary<string, string> { ["Authorization"] = "Bearer " + Key },
        ["modes"] = modes,
        ["allow"] = allow,
    };

    /// <summary>Not the key: a record prints all it has.</summary>
    public override string ToString() => $"Crew's tools at port {Port}";
}
