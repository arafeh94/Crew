using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Ai;

/// <summary>
/// Crew's own Jeff client: Jeff's web API called directly over HTTP (no SDK, no Relay). Jeff is Crew's decision
/// model; it is set up when there's an API key (Settings → Models). Two calls:
/// <list type="bullet">
/// <item><c>GET /v1/functions</c>: every function with its input, context fields and labels (read once, kept).</item>
/// <item><c>POST /v1/decide</c>: one call; Jeff's servers decide and answer with the value, how sure they are,
/// whether they held back (below the function's calibrated threshold), and every option's probability.</item>
/// </list>
/// Auth is <c>Authorization: Bearer &lt;key&gt;</c>. Errors come back as <c>{"error":{"type","message"}}</c>.
/// </summary>
public sealed class JeffClient(HttpClient http, string? key, string baseUrl = JeffClient.DefaultUrl)
{
    public const string DefaultUrl = "https://api.jeffhub.ai";

    /// <summary>How long one call may take.</summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(45);

    /// <summary>Shown wherever Jeff is needed but has no key.</summary>
    public const string NotConfigured = "Jeff isn't set up: add its API key in Settings → Agentic → Models.";

    private readonly string _base = baseUrl.TrimEnd('/');
    private IReadOnlyList<JsonElement>? _functions;

    /// <summary>Jeff is set up: it has an API key.</summary>
    public bool Configured => !string.IsNullOrWhiteSpace(key);

    /// <summary>Every function Jeff serves (its /v1/functions entries), read once.</summary>
    public async Task<IReadOnlyList<JsonElement>> FunctionsAsync(CancellationToken ct)
    {
        if (_functions is { } known) return known;
        using var doc = await SendAsync(HttpMethod.Get, "/v1/functions", null, ct);
        var list = doc.RootElement.TryGetProperty("functions", out var f) && f.ValueKind == JsonValueKind.Array
            ? f.EnumerateArray().Select(e => e.Clone()).ToList()
            : [];
        return _functions = list;
    }

    /// <summary>The functions' ids, for pickers.</summary>
    public async Task<IReadOnlyList<string>> FunctionIdsAsync(CancellationToken ct) =>
        (await FunctionsAsync(ct)).Select(f => Str(f, "id")).OfType<string>().ToList();

    /// <summary>A function by its id or one of its aliases; null when Jeff has none by that name.</summary>
    public async Task<JsonElement?> FunctionAsync(string reference, CancellationToken ct)
    {
        foreach (var f in await FunctionsAsync(ct))
            if (Str(f, "id") == reference || (f.TryGetProperty("aliases", out var a) && a.ValueKind == JsonValueKind.Array
                    && a.EnumerateArray().Any(x => x.GetString() == reference)))
                return f;
        return null;
    }

    /// <summary>
    /// What a caller sends for a function, in Crew's describe shape (<see cref="DecisionSetup.Parse"/>): its input,
    /// its context fields (by code name, required or not) and where its labels come from.
    /// </summary>
    public async Task<JsonElement?> DescribeAsync(string reference, CancellationToken ct) =>
        await FunctionAsync(reference, ct) is { } f ? Describe(f) : null;

    /// <summary>A /v1/functions entry in Crew's describe shape.</summary>
    public static JsonElement Describe(JsonElement f)
    {
        var context = new JsonArray();
        if (f.TryGetProperty("context", out var c) && c.ValueKind == JsonValueKind.Array)
            foreach (var field in c.EnumerateArray())
                context.Add(new JsonObject
                {
                    ["name"] = Str(field, "code_name") ?? Str(field, "key"),
                    ["required"] = field.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True,
                    ["description"] = Str(field, "description") ?? "",
                });
        var spec = f.TryGetProperty("labels", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
        var source = spec.ValueKind == JsonValueKind.Object ? Str(spec, "source") ?? "fixed" : "fixed";
        var labels = new JsonObject { ["from"] = source };
        if (spec.ValueKind == JsonValueKind.Object)
        {
            if (spec.TryGetProperty("fixed", out var fx) && fx.ValueKind == JsonValueKind.Object) labels["options"] = JsonNode.Parse(fx.GetRawText());
            if (spec.TryGetProperty("max", out var m) && m.ValueKind == JsonValueKind.Number) labels["max"] = m.GetInt32();
            labels["reserved_keys"] = spec.TryGetProperty("fixed_first", out var ff) && ff.ValueKind == JsonValueKind.Object
                ? new JsonArray([.. ff.EnumerateObject().Select(p => (JsonNode?)JsonValue.Create(p.Name))])
                : new JsonArray();
        }
        var input = f.TryGetProperty("input", out var i) && i.ValueKind == JsonValueKind.Object ? i : default;
        var described = new JsonObject
        {
            ["function"] = Str(f, "id"),
            ["interface"] = Str(f, "interface"),
            ["input"] = new JsonObject
            {
                ["name"] = input.ValueKind == JsonValueKind.Object ? Str(input, "key") ?? "input" : "input",
                ["description"] = input.ValueKind == JsonValueKind.Object ? Str(input, "description") ?? "" : "",
            },
            ["context"] = context,
            ["labels"] = labels,
        };
        return JsonDocument.Parse(described.ToJsonString()).RootElement.Clone();
    }

    /// <summary>
    /// Asks a function. <paramref name="prompt"/> is <c>{"input": …, "context": {…}, "labels": {…}}</c> (labels in
    /// their order), or plain text as the input. Never holds back on Jeff's side ("return"): a low-confidence answer
    /// comes back marked abstained.
    /// </summary>
    public async Task<DecisionEngine.Answer> DecideAsync(string function, string prompt, CancellationToken ct)
    {
        if (!Configured) throw new InvalidOperationException(NotConfigured);
        var log = AiLog.Current;
        var entry = log?.Start("decide", prompt, null, "Jeff", function, null);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var a = await DecideOnceAsync(function, prompt, ct);
            var said = a.Value + (a.Confidence is { } c ? $" (confidence {c.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)})" : "")
                + (a.Abstained ? " [abstained: low confidence]" : "");
            if (entry is not null) log!.End(entry, said, null, null, null, sw.ElapsedMilliseconds);
            return a;
        }
        catch (Exception ex)
        {
            if (entry is not null) log!.End(entry, null, ex is OperationCanceledException ? "Cancelled" : ex.Message, null, null, sw.ElapsedMilliseconds);
            throw;
        }
    }

    private async Task<DecisionEngine.Answer> DecideOnceAsync(string function, string prompt, CancellationToken ct)
    {
        var id = await FunctionAsync(function, ct) is { } f ? Str(f, "id") ?? function : function;
        var call = new JsonObject { ["function"] = id };
        var trimmed = prompt.Trim();
        JsonNode? parsed = null;
        if (trimmed.StartsWith('{')) { try { parsed = JsonNode.Parse(trimmed); } catch (JsonException) { } }
        if (parsed is JsonObject o && o.ContainsKey("input"))
        {
            call["input"] = o["input"]?.DeepClone();
            if (o["context"] is JsonObject ctx && ctx.Count > 0) call["context"] = ctx.DeepClone();
            if (o["labels"] is { } labels) call["labels"] = labels.DeepClone();
        }
        else call["input"] = trimmed;
        var body = new JsonObject { ["calls"] = new JsonArray(call), ["on_low_confidence"] = "return" };

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(CallTimeout);
        using var doc = await SendAsync(HttpMethod.Post, "/v1/decide", body.ToJsonString(), cts.Token);
        if (!doc.RootElement.TryGetProperty("decisions", out var ds) || ds.ValueKind != JsonValueKind.Array || ds.GetArrayLength() == 0)
            throw new JeffException("ContractError", "Jeff answered without a decision.", 0);
        return Answer(ds[0]);
    }

    /// <summary>A decision object as Crew's answer: value, confidence, held back, and every option's probability (highest first).</summary>
    public static DecisionEngine.Answer Answer(JsonElement d)
    {
        var value = d.TryGetProperty("value", out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString()!,
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => v.GetRawText(),
        } : "";
        double? confidence = d.TryGetProperty("confidence", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : null;
        var abstained = d.TryGetProperty("abstained", out var a) && a.ValueKind == JsonValueKind.True;
        var scores = d.TryGetProperty("probabilities", out var p) && p.ValueKind == JsonValueKind.Object
            ? p.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Number)
                .Select(x => new KeyValuePair<string, double>(x.Name, x.Value.GetDouble()))
                .OrderByDescending(x => x.Value).ToList()
            : null;
        return new DecisionEngine.Answer(value, confidence, abstained, scores);
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method, string path, string? json, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, _base + path);
        if (Configured) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key!.Trim());
        request.Headers.UserAgent.ParseAdd("Crew");
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct); }
        catch (HttpRequestException ex) { throw new JeffException("BackendUnavailable", "Couldn't reach Jeff: " + ex.Message, 0); }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode)
            {
                try { return JsonDocument.Parse(text); }
                catch (JsonException) { throw new JeffException("EngineError", "Jeff's answer wasn't JSON.", (int)response.StatusCode); }
            }
            throw Error(response.StatusCode, text);
        }
    }

    /// <summary>Jeff's error body as an exception with a message a lead can act on.</summary>
    public static JeffException Error(HttpStatusCode status, string body)
    {
        string? type = null, message = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object)
            {
                type = Str(e, "type");
                message = Str(e, "message");
            }
        }
        catch (JsonException) { }
        var plain = status switch
        {
            HttpStatusCode.Unauthorized => "Jeff refused the API key: check it in Settings → Agentic → Models.",
            HttpStatusCode.PaymentRequired => "Jeff's usage limit is reached for this period.",
            HttpStatusCode.TooManyRequests => "Jeff is rate limiting: try again in a moment.",
            (HttpStatusCode)529 => "Jeff is busy: try again in a moment.",
            _ => message ?? (body.Length > 300 ? body[..300] : body),
        };
        return new JeffException(type ?? "EngineError", plain, (int)status);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>An error from Jeff: its type (Unauthorised, RateLimited, MissingContext …) and a plain message.</summary>
public sealed class JeffException(string type, string message, int status) : Exception(message)
{
    public string Type { get; } = type;
    public int Status { get; } = status;
}
