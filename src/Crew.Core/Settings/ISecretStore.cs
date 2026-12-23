namespace Crew.Core.Settings;

public interface ISecretStore
{
    string? Get(string resource);
    void Set(string resource, string value);
    void Remove(string resource);
    /// <summary>The names kept that start with <paramref name="prefix"/> (any case); none where the store can't list.</summary>
    IEnumerable<string> Names(string prefix) => [];
}

public static class SecretNames
{
    public const string Jira = "Crew/Jira";
    public const string Relay = "Crew/Relay";
    public const string Jeff = "Crew/Jeff";
    /// <summary>The team's key-value store (<see cref="Crew.Core.Kv.KvClient"/>): its API key.</summary>
    public const string Kv = "Crew/Kv";
    /// <summary>The Teams chat subscription Crew made for the Crew chat relay: its id and its clientState (a secret Graph
    /// sends back with each notification), as JSON.</summary>
    public const string TeamsChatRelay = "Crew/TeamsChatRelay";
}
