using Crew.Core.Settings;
using Windows.Security.Credentials;

namespace Crew.App.Services;

/// <summary>Secrets in Windows Credential Locker. Never written to settings.json or logs.</summary>
public sealed class VaultSecretStore : ISecretStore
{
    private const string UserName = "crew";
    private readonly PasswordVault _vault = new();

    public string? Get(string resource)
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
    }

    public void Remove(string resource)
    {
        try { _vault.Remove(_vault.Retrieve(resource, UserName)); }
        catch (Exception) { /* nothing stored */ }
    }
}
