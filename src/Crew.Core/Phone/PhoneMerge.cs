using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Crew.Core.Git;
using Crew.Core.Settings;

namespace Crew.Core.Phone;

/// <summary>
/// The merge methods a phone may pick, and what may be put into a project's command from outside. The command's own words
/// never leave the PC: the phone has an opaque id and the command's title.
/// </summary>
public static partial class PhoneMerge
{
    /// <summary>The project's commands first, then what GitHub allows.</summary>
    /// <param name="id">The opaque name of something of this PC.</param>
    public static IReadOnlyList<(string Id, MergeMethods.Option Option)> Methods(IReadOnlyList<MergeMethods.Option> options, Func<string, string> id) =>
        [.. options.OrderBy(o => o.Command is null).Select(o => (o.Command is null ? o.Id : "c-" + id(o.Id), o))];

    public static JsonNode Of(string id, MergeMethods.Option o, IEnumerable<string> branches, Func<string, string> opaque) => PhoneRecord.Object(("id", id),
        ("name", o.Command is null ? o.Label : string.IsNullOrWhiteSpace(o.Command.Title) ? "Command" : o.Command.Title.Trim()), ("kind", o.Command is null ? "github" : "command"),
        ("inputs", o.Command is null ? null : MergeMethods.Inputs(o.Command.Command).Select(i => (JsonNode)PhoneRecord.Object(("id", InputId(i, opaque)), ("label", i.Label),
            ("options", i.Kind == CommandInputs.Kind.Branch ? branches : null)))));

    private static string InputId(CommandInputs.Input i, Func<string, string> opaque) => "i-" + opaque(i.Token);

    /// <summary>The phone's values by the command's own placeholders, or the sentence that says what is wrong with them.</summary>
    /// <param name="agent">The command is an agent's first message; otherwise a shell reads it.</param>
    public static (IReadOnlyDictionary<string, string> Typed, string? Error) Fill(ProjectCommand command, bool agent, PullRequest pr, IReadOnlyDictionary<string, string> values, IReadOnlyCollection<string> branches, Func<string, string> opaque)
    {
        var typed = new Dictionary<string, string>();
        foreach (var i in MergeMethods.Inputs(command.Command))
        {
            if (!values.TryGetValue(InputId(i, opaque), out var v) || v.Trim().Length == 0) return (typed, $"Fill in {i.Label}.");
            v = v.Trim();
            if (i.Kind == CommandInputs.Kind.Branch && !branches.Contains(v)) return (typed, $"Choose {i.Label} from the list.");
            if (v.Length > 200 || v.Any(char.IsControl) || v.StartsWith('-') || !agent && !Plain(v)) return (typed, $"{i.Label} has characters that a command can't take from the phone.");
            typed[i.Token] = v;
        }
        // The shell reads the pull request's own words too, and those are anybody's who can open one.
        if (!agent)
            foreach (var token in CommandInputs.Parse(command.Command).Select(i => i.Token).Except(typed.Keys))
                if (MergeMethods.Fill(token, pr, typed) is { Length: > 0 } own && !Plain(own)) return (typed, $"This pull request's {token.Trim('{', '}').Trim().ToLowerInvariant()} has characters that a command can't take. Run it on your PC.");
        return (typed, null);
    }

    /// <summary>Nothing in it means something to cmd or PowerShell, and no word of it is an option.</summary>
    public static bool Plain(string value) => Harmless().IsMatch(value) && !value.Split(' ').Any(w => w.Length > 1 && w[0] is '-' or '/');

    [GeneratedRegex(@"\A[\p{L}\p{N} _./:+=-]+\z")]
    private static partial Regex Harmless();
}
