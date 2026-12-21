using Crew.Core.Settings;
using Windows.Security.Credentials;

namespace Crew.App.Services;

/// <summary>Secrets in Windows Credential Locker. Never written to settings.json or logs.</summary>
public sealed class VaultSecretStore : ISecretStore
{
    private const string UserName = "crew";
    private readonly PasswordVault _vault = new();
    // Credential Locker reads are slow (100s of ms); keep what we read in memory until it changes. The locker matches
    // names in any case (…/TOKEN finds …/token), so the cache does too: a name written in one case and read in another
    // gets the value written, not an older one.
    private readonly Dictionary<string, string?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public string? Get(string resource)
    {
        lock (_gate) if (_cache.TryGetValue(resource, out var hit)) return hit;
        var value = Read(resource);
        lock (_gate) _cache[resource] = value;
        return value;
    }

    private string? Read(string resource)
    {
        try
        {
            var c = _vault.Retrieve(resource, UserName);
            c.RetrievePassword();
            return string.IsNullOrEmpty(c.Password) ? null : c.Password;
        }
        catch (Exception) // Retrieve throws (COMException 0x80070490) when nothing is stored
        {
            return null;
        }
    }

    public void Set(string resource, string value)
    {
        Remove(resource);
        _vault.Add(new PasswordCredential(resource, UserName, value));
        lock (_gate) _cache[resource] = value;
    }

    /// <summary>The names kept under <paramref name="prefix"/> (any case): the locker's list, never a password.</summary>
    public IEnumerable<string> Names(string prefix)
    {
        try
        {
            return _vault.RetrieveAll().Select(c => c.Resource)
                .Where(r => r.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception) // an empty or unreadable locker
        {
            return [];
        }
    }

    public void Remove(string resource)
    {
        try { _vault.Remove(_vault.Retrieve(resource, UserName)); }
        catch (Exception) { /* nothing stored */ }
        lock (_gate) _cache[resource] = null;
    }
}
