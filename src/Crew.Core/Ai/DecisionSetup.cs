using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Crew.Core.Settings;

namespace Crew.Core.Ai;

/// <summary>An action Crew offers a decision model to choose: Key is what the model answers, Label what people read.</summary>
public record DecisionAction(string Key, string Label);

/// <summary>One context field a decision function asks for.</summary>
public record DecisionField(string Name, bool Required, string Description, string? Default);

/// <summary>
/// A decision function as Relay's `describe` gives it (Jeff's): what it reads, the context it needs, and where its
/// options come from. <see cref="LabelsFrom"/> "caller" means Crew's actions are the options; "fixed" means the
/// function has its own (<see cref="FixedOptions"/>; none for a yes-or-no decision).
/// </summary>
public record DecisionFunction(string Id, string InputName, string InputDescription, IReadOnlyList<DecisionField> Context,
    string LabelsFrom, IReadOnlyList<string> FixedOptions, int? MaxLabels, IReadOnlyList<string> ReservedLabels)
{
    public bool TakesActions => LabelsFrom == "caller";
}

/// <summary>
/// Settings → Models → Decision model, when the pick is a decision function (Jeff): Crew supplies the actions, and the
/// lead describes the situation in plain words, which the AI chain (through Relay) turns into the function's context
/// fields. <see cref="Prompt"/> is what Crew then sends the function for one decision.
/// </summary>
public static class DecisionSetup
{
    /// <summary>The actions Crew offers for now. The keys are single words: Jeff refuses keys that look like numbers.</summary>
    public static readonly IReadOnlyList<DecisionAction> Actions =
    [
        new("flag_perfect", "flag perfect"),
        new("flag_ignore", "flag ignore"),
        new("flag_delete", "flag delete"),
        new("flag_report", "flag report"),
        new("flag_notify", "flag notify"),
    ];

    /// <summary>Reads the description Relay's `describe` returns for a Jeff function; null when it isn't one.</summary>
    public static DecisionFunction? Parse(JsonElement d)
    {
        if (d.ValueKind != JsonValueKind.Object || Str(d, "function") is not { } id) return null;
        var input = d.TryGetProperty("input", out var i) && i.ValueKind == JsonValueKind.Object ? i : default;
        var fields = d.TryGetProperty("context", out var c) && c.ValueKind == JsonValueKind.Array
            ? c.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.Object && Str(f, "name") is not null)
                .Select(f => new DecisionField(Str(f, "name")!, f.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True,
                    Str(f, "description") ?? "", Str(f, "default")))
                .ToList()
            : [];
        var labels = d.TryGetProperty("labels", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
        var from = labels.ValueKind == JsonValueKind.Object ? Str(labels, "from") ?? "fixed" : "fixed";
        var options = labels.ValueKind == JsonValueKind.Object && labels.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Object
            ? o.EnumerateObject().Select(p => p.Name).ToList()
            : [];
        int? max = labels.ValueKind == JsonValueKind.Object && labels.TryGetProperty("max", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt32() : null;
        var reserved = labels.ValueKind == JsonValueKind.Object && labels.TryGetProperty("reserved_keys", out var rk) && rk.ValueKind == JsonValueKind.Array
            ? rk.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];
        return new DecisionFunction(id,
            input.ValueKind == JsonValueKind.Object ? Str(input, "name") ?? "input" : "input",
            input.ValueKind == JsonValueKind.Object ? Str(input, "description") ?? "" : "",
            fields, from, options, max, reserved);
    }

    /// <summary>The JSON the AI answers with: one string per context field, the required ones required.</summary>
    public static JsonElement ContextSchema(DecisionFunction f)
    {
        var props = new JsonObject();
        foreach (var field in f.Context)
            props[field.Name] = new JsonObject { ["type"] = "string", ["description"] = field.Description };
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = props,
            ["required"] = new JsonArray(f.Context.Where(x => x.Required).Select(x => (JsonNode)JsonValue.Create(x.Name)!).ToArray()),
        };
        return JsonDocument.Parse(schema.ToJsonString()).RootElement.Clone();
    }

    public static string ContextPrompt(string text, DecisionFunction f)
    {
        var b = new StringBuilder();
        b.AppendLine("Crew, a Jira dashboard for a software team lead, asks a decision model to choose between actions.");
        b.AppendLine($"The decision model ({f.Id}) reads {f.InputName}: {f.InputDescription}");
        b.AppendLine("Before it decides, it needs these facts about the situation (its context):");
        foreach (var field in f.Context)
            b.AppendLine($"- {field.Name}{(field.Required ? "" : " (optional)")}: {field.Description}");
        b.AppendLine();
        b.AppendLine("Fill each field from the lead's description below, in plain words, as the field's description asks (usually one short sentence).");
        b.AppendLine("Use only what the description says or clearly implies; leave out an optional field it says nothing about. Don't invent names or facts.");
        b.AppendLine("Answer as JSON: {" + string.Join(", ", f.Context.Select(x => $"\"{x.Name}\": \"...\"")) + "}");
        b.AppendLine();
        b.AppendLine("Lead's description:");
        b.AppendLine(text.Trim());
        return b.ToString();
    }

    /// <summary>The lead's words → the function's context fields, through the AI chain (Settings → Relay).</summary>
    public static async Task<(Dictionary<string, string>? Context, string? Error)> WriteContextAsync(IRelay relay, string text, DecisionFunction f,
        CrewSettings s, CancellationToken ct, IModelHealth? health = null)
    {
        using var aiLabel = Crew.Core.Ai.AiLog.As("Decision setup");
        if (f.Context.Count == 0) return (new Dictionary<string, string>(), null);
        var (ok, error) = await RelayTargets.AskFirstAsync<Dictionary<string, string>>(relay, ContextPrompt(text, f), ContextSchema(f), s,
            (AskResult r, out Dictionary<string, string>? c) => TryParseContext(r, f, out c), ct, health);
        return ok is { } r ? (r.Parsed, null) : (null, error);
    }

    /// <summary>The AI's answer → the fields the function knows, as trimmed text; blank and unknown ones dropped.</summary>
    public static bool TryParseContext(AskResult r, DecisionFunction f, out Dictionary<string, string>? context)
    {
        context = null;
        try
        {
            JsonDocument? doc = null;
            JsonElement root;
            if (r.Json is { ValueKind: JsonValueKind.Object } j) root = j;
            else if (r.Answer is { } a) { doc = JsonDocument.Parse(RelayTargets.StripFence(a)); root = doc.RootElement; }
            else return false;
            using (doc)
            {
                if (root.ValueKind != JsonValueKind.Object) return false;
                var known = f.Context.Select(x => x.Name).ToHashSet();
                context = root.EnumerateObject()
                    .Where(p => known.Contains(p.Name) && p.Value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                    .Select(p => (p.Name, Value: (p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText()).Trim()))
                    .Where(p => p.Value.Length > 0)
                    .ToDictionary(p => p.Name, p => p.Value);
                return context.Count > 0;
            }
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Required fields still without a value (a field with a default fills itself).</summary>
    public static IReadOnlyList<string> Missing(DecisionFunction f, IReadOnlyDictionary<string, string>? context) =>
        f.Context.Where(x => x.Required && x.Default is null && (context is null || !context.TryGetValue(x.Name, out var v) || string.IsNullOrWhiteSpace(v)))
            .Select(x => x.Name).ToList();

    /// <summary>
    /// The options Crew passes: its actions, key → label, for a function that takes the caller's options (without its
    /// reserved keys, up to its maximum); none for a function with its own.
    /// </summary>
    public static IReadOnlyList<DecisionAction> Options(DecisionFunction f, IReadOnlyList<DecisionAction> actions) =>
        f.TakesActions
            ? actions.Where(a => !f.ReservedLabels.Contains(a.Key)).Take(f.MaxLabels ?? int.MaxValue).ToList()
            : [];

    /// <summary>The prompt for one decision, as Relay's Jeff provider reads it: {"input", "context", "labels"}.</summary>
    public static string Prompt(DecisionFunction f, string input, IReadOnlyDictionary<string, string>? context, IReadOnlyList<DecisionAction> actions)
    {
        var o = new JsonObject { ["input"] = input };
        var ctx = new JsonObject();
        foreach (var (name, value) in context ?? new Dictionary<string, string>())
            if (!string.IsNullOrWhiteSpace(value) && f.Context.Any(x => x.Name == name)) ctx[name] = value;
        if (ctx.Count > 0) o["context"] = ctx;
        var options = Options(f, actions);
        if (options.Count > 0)
        {
            var labels = new JsonObject();
            foreach (var a in options) labels[a.Key] = a.Label;
            o["labels"] = labels;
        }
        return o.ToJsonString();
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
