using Crew.Core.Settings;

namespace Crew.Core.Git;

/// <summary>One of Ask Claude's agents, kept between chats: what it's called, its role (by name) and what it runs on.</summary>
public sealed class AgentMember
{
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    /// <summary>Relay's provider and model; no provider: the same as the chat.</summary>
    public string? Provider { get; set; }
    public string? Model { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool SameAsChat => Provider is not { Length: > 0 };
}

/// <summary>What an agent is for. <see cref="About"/> goes into its prompt; without <see cref="Edits"/> it only reads.</summary>
public sealed class AgentRole
{
    public string Name { get; set; } = "";
    public string About { get; set; } = "";
    public bool Edits { get; set; }
    /// <summary>A few words for the list, when <see cref="About"/>'s first line is too long for one.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Brief { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string Line => Brief ?? About.Trim().Split('\n')[0].Trim();
}

/// <summary>
/// The agents Ask Claude leads (<see cref="CrewSettings.GitAskTeam"/>): the first <see cref="CrewSettings.GitAskAgents"/>
/// of them work with it. The chat's model gives each a part that fits its role (Relay's named agents).
/// </summary>
public static class AgentTeam
{
    /// <summary>The role that takes any part: what a new agent is, until the user gives it another.</summary>
    public const string Anything = "Generalist";

    /// <summary>The well-known roles, always in the list, before the ones the user defined.</summary>
    public static readonly IReadOnlyList<AgentRole> WellKnown =
    [
        new() { Name = Anything, Brief = "Takes any part", Edits = true, About = "You take whatever part you are given: find out, plan, write, test, review or fix. Do what the part asks and no more, in the style of the code around it, and check your work before you report." },
        new() { Name = "Researcher", Brief = "Reads and explains", About = "You find things out: read the code, its history and its docs, and explain how it works and why, with the files and lines that show it." },
        new() { Name = "Architect", Brief = "Plans how to build it", About = "You plan how something should be built so it fits the code that is there: the files to change, the order, the risks, and the simplest design that does the job." },
        new() { Name = "Developer", Brief = "Writes and changes code", Edits = true, About = "You write and change code: the smallest change that does the job, in the style of the code around it, and you check that it builds." },
        new() { Name = "Tester", Brief = "Writes and runs tests", Edits = true, About = "You write and run tests for what was asked, the failing cases as well as the good ones, and report exactly what passed, what failed and why." },
        new() { Name = "Reviewer", Brief = "Looks for mistakes", About = "You review code for real mistakes: wrong results, missed cases, broken callers. Report only what you checked, the worst first, each with its file and line and how it goes wrong." },
        new() { Name = "Debugger", Brief = "Finds why something fails", Edits = true, About = "You find why something fails: reproduce it, follow it to its cause, and prove the cause before you fix it." },
        new() { Name = "Security", Brief = "Looks for weak spots", About = "You look for weak spots in this project's own code so they can be fixed: missing permission checks, unsafe input, exposed secrets, risky dependencies. Say how serious each is and how to fix it. Never write out a secret's value." },
        new() { Name = "Designer", Brief = "Screens, layout and wording", Edits = true, About = "You work on screens: layout, spacing, states, accessibility and short plain wording, with the components and colours the project already has." },
        new() { Name = "DevOps", Brief = "Builds, deploys and logs", Edits = true, About = "You look after builds, containers, pipelines, deployment settings and logs. Never deploy, or change a running system, unless your part says so." },
        new() { Name = "Writer", Brief = "Docs and release notes", Edits = true, About = "You write docs, release notes and comments in short plain words, and check each statement against the code." },
    ];

    private static readonly string[] Names =
    [
        "Maya", "Omar", "Lena", "Theo", "Nora", "Sami", "Ivy", "Hugo", "Layla", "Adam", "Zara", "Noah", "Hana", "Leo", "Salma", "Finn",
        "Mira", "Karim", "Alma", "Jude", "Dina", "Oscar", "Rami", "Clara", "Yara", "Max", "Farah", "Ezra", "Tala", "Milo", "Aya", "Felix",
    ];

    public const int NameLength = 24;

    public static IReadOnlyList<AgentRole> Roles(CrewSettings s) => [.. WellKnown, .. s.AgentRoles];

    /// <summary>The role by name; one that is gone only reads.</summary>
    public static AgentRole Role(CrewSettings s, string name) =>
        Roles(s).FirstOrDefault(r => Same(r.Name, name)) ?? new AgentRole { Name = name };

    /// <summary>The agents, with new ones after them until there are <paramref name="count"/>: a name nobody has, and the role that takes any part.</summary>
    public static List<AgentMember> Filled(IReadOnlyList<AgentMember> team, int count, Random random)
    {
        var all = team.ToList();
        while (all.Count < count)
        {
            var free = Names.Where(n => all.All(a => !Same(a.Name, n))).ToList();
            all.Add(new AgentMember { Name = free[random.Next(free.Count)], Role = Anything });
        }
        return all;
    }

    /// <summary>Whether the agent at <paramref name="index"/> can be called that: not empty, nobody else's, and not a word Relay uses.</summary>
    public static bool CanName(IReadOnlyList<AgentMember> team, int index, string name)
    {
        name = name.Trim();
        return name.Length is > 0 and <= NameLength && name.IndexOfAny(['"', '\n', '\r']) < 0 && !Same(name, "lead") && !Same(name, "all")
            && !team.Where((_, i) => i != index).Any(m => Same(m.Name, name));
    }

    /// <summary>Why a new role can't be saved like this; null when it can.</summary>
    public static string? Problem(CrewSettings s, string name, string about) =>
        name.Trim().Length == 0 ? "Give it a name"
        : Roles(s).Any(r => Same(r.Name, name)) ? $"There is a {name.Trim()} already"
        : about.Trim().Length == 0 ? "Say what it does" : null;

    /// <summary>The agents of an ask, as Relay takes them. A read-only chat caps them all there.</summary>
    public static IReadOnlyList<Ai.NamedAgent> Ask(CrewSettings s, int count) =>
        [.. Filled(s.GitAskTeam, count, new Random(0)).Take(count).Select(m =>
        {
            var role = Role(s, m.Role);
            return new Ai.NamedAgent(m.Name, role.Name, role.About, m.SameAsChat ? null : m.Provider, m.SameAsChat ? null : m.Model, role.Edits ? "auto" : "readonly");
        })];

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
