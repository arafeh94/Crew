using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crew.Core.Phone;

/// <summary>
/// One record of docs/phone-protocol.md: its type, its key and its fields. <see cref="Of"/> leaves fields without a value
/// out and writes times as milliseconds since 1970.
/// </summary>
public sealed record PhoneRecord(string Type, string Key, JsonObject Data)
{
    public const int Version = 1;

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static PhoneRecord Of(string type, string key, params (string Name, object? Value)[] fields) => new(type, key, Object(fields));

    public static JsonObject Object(params (string Name, object? Value)[] fields)
    {
        var o = new JsonObject();
        foreach (var (name, value) in fields)
            if (Node(value) is { } node) o[name] = node;
        return o;
    }

    private static JsonNode? Node(object? value) => value switch
    {
        null or "" => null,
        JsonArray { Count: 0 } => null,
        JsonNode n => n,
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        long l => JsonValue.Create(l),
        DateTimeOffset t => JsonValue.Create(t.ToUnixTimeMilliseconds()),
        IEnumerable<string> list => list.ToArray() is { Length: > 0 } all ? new JsonArray([.. all.Select(x => (JsonNode?)JsonValue.Create(x))]) : null,
        IEnumerable<JsonNode> list => list.ToArray() is { Length: > 0 } all ? new JsonArray([.. all]) : null,
        _ => throw new ArgumentException("No JSON for " + value.GetType().Name),
    };

    public string ToText() => new JsonObject { ["v"] = Version, ["t"] = Type, ["k"] = Key, ["d"] = Data.DeepClone() }.ToJsonString(Json);

    /// <summary>The record in an item, or null for anything else (another version, not a record): never throws, it's another device's text.</summary>
    public static PhoneRecord? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        try
        {
            if (JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { MaxDepth = 32 }) is not JsonObject o) return null;
            if (o["v"] is not JsonValue v || !v.TryGetValue<int>(out var version) || version != Version) return null;
            if (o["t"] is not JsonValue t || !t.TryGetValue<string>(out var type) || o["k"] is not JsonValue k || !k.TryGetValue<string>(out var key)) return null;
            if (type.Length == 0 || key.Length == 0 || o["d"] is not JsonObject d) return null;
            _ = d.Count; // a name written twice throws here, not later
            o.Remove("d");
            return new PhoneRecord(type, key, d);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or FormatException) { return null; }
    }

    public string? Text(string name)
    {
        try { return Data[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null; }
        catch (ArgumentException) { return null; } // a name written twice
    }

    public long? Number(string name)
    {
        try { return Data[name] is not JsonValue v ? null : v.TryGetValue<long>(out var n) ? n : v.TryGetValue<double>(out var x) && double.IsFinite(x) && Math.Abs(x) < 9e15 ? (long)x : null; }
        catch (ArgumentException) { return null; }
    }
}

/// <summary>
/// The ids of the PC's items. Ids aren't encrypted on the server, so they are an HMAC of the record's type and key with a
/// secret only this PC has: they say nothing, and the same record always has the same one.
/// </summary>
public sealed class PhoneIds(byte[] secret)
{
    public const string Prefix = "p_";

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(32);

    public string Of(string type, string key) => Prefix + Hex(type + "|" + key);

    /// <summary>This PC's own id in its `pc` record.</summary>
    public string Pc => Hex("this pc")[..16];

    /// <summary>A short name for something the phone must not see as it is (a folder on this PC).</summary>
    public string Opaque(string what) => Hex("name|" + what)[..16];

    private string Hex(string text) => Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(text)))[..32].ToLowerInvariant();
}
