namespace Crew.Core.Settings;

public interface ISecretStore
{
    string? Get(string resource);
    void Set(string resource, string value);
    void Remove(string resource);
}

public static class SecretNames
{
    public const string Jira = "Crew/Jira";
    public const string Relay = "Crew/Relay";
    public const string Jeff = "Crew/Jeff";
}
