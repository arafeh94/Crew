using Crew.Core.Settings;
using Crew.Core.Sql;

namespace Crew.Core.Runs;

/// <summary>
/// Where run configurations, database connections and Project settings are kept: one JSON file in Crew's local state
/// (run-configs.json, by repo folder), never in the repo. Database passwords and secret project variables are never in
/// it: they go to the credential locker (<see cref="ISecretStore"/>) under <see cref="SecretName"/> (by connection)
/// and <see cref="ProjectSecretName"/> (by repo and variable).
/// </summary>
public sealed class RunConfigStore
{
    private readonly string _path;
    private readonly ISecretStore? _secrets;
    private RunConfigFile? _file;
    private string? _written;

    public RunConfigStore(string path, ISecretStore? secrets)
    {
        _path = path;
        _secrets = secrets;
    }

    /// <summary>Something was saved (another view showing the same file's configurations updates).</summary>
    public event Action<string>? Changed;

    private RunConfigFile File => _file ??= Load();

    private RunConfigFile Load()
    {
        try { return RunConfigFile.Parse(System.IO.File.Exists(_path) ? _written = System.IO.File.ReadAllText(_path) : null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new RunConfigFile(); }
    }

    /// <summary>The repo's configurations and connections (made when it has none).</summary>
    public RepoRuns For(string repo) => File.For(repo);

    /// <summary>Writes the file (only when it changed). False: it couldn't be written.</summary>
    public bool Save(string repo)
    {
        var json = File.ToJson();
        if (json != _written)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var temp = _path + ".tmp";
                System.IO.File.WriteAllText(temp, json);
                System.IO.File.Move(temp, _path, overwrite: true);
                _written = json;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        Changed?.Invoke(repo);
        return true;
    }

    /// <summary>The configuration ran: it's its file's default from now on.</summary>
    public void Used(string repo, RunConfig c, DateTimeOffset now)
    {
        c.LastUsed = now;
        Save(repo);
    }

    public static string SecretName(string connectionId) => "Crew/Sql/" + connectionId;

    /// <summary>The connection's password from the locker (null: none kept).</summary>
    public string? Password(string connectionId) => _secrets?.Get(SecretName(connectionId));

    /// <summary>Keeps the password in the locker (empty or null: removes it). Never in the JSON file, never logged.</summary>
    public void SetPassword(string connectionId, string? password)
    {
        if (_secrets is null) return;
        if (string.IsNullOrEmpty(password)) _secrets.Remove(SecretName(connectionId));
        else _secrets.Set(SecretName(connectionId), password);
    }

    /// <summary>
    /// A project secret's name in the locker: "Crew/Project/&lt;repo&gt;/&lt;variable&gt;", the repo as a short hash of its
    /// folder (any case, either slash), so two repos' DATABASE_URL never meet.
    /// </summary>
    public static string ProjectSecretName(string repo, string variable) => $"Crew/Project/{RepoKey(repo)}/{variable.Trim()}";

    private static string RepoKey(string repo)
    {
        var folder = repo.Trim().TrimEnd('\\', '/').Replace('/', '\\').ToLowerInvariant();
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(folder)))[..12].ToLowerInvariant();
    }

    /// <summary>The names the repo's project secrets are kept under (where the locker can list them).</summary>
    public IReadOnlyList<string> ProjectSecretNames(string repo)
    {
        if (_secrets is null) return [];
        var prefix = ProjectSecretName(repo, "");
        return _secrets.Names(prefix).Where(n => n.Length > prefix.Length && n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(n => n[prefix.Length..]).ToList();
    }

    /// <summary>A secret project variable's value from the locker (null: none kept).</summary>
    public string? ProjectSecret(string repo, string variable) => _secrets?.Get(ProjectSecretName(repo, variable));

    /// <summary>Keeps a secret project variable's value in the locker (empty or null: removes it). Never in the JSON file.</summary>
    public void SetProjectSecret(string repo, string variable, string? value)
    {
        if (_secrets is null) return;
        if (string.IsNullOrEmpty(value)) _secrets.Remove(ProjectSecretName(repo, variable));
        else _secrets.Set(ProjectSecretName(repo, variable), value);
    }

    /// <summary>
    /// Adds a connection, or keeps its changes; <paramref name="password"/> goes to the locker (null: the one there
    /// stays). False: the file couldn't be written, and nothing changed.
    /// </summary>
    public bool SaveConnection(string repo, SqlConnectionInfo connection, string? password)
    {
        var all = For(repo).Connections;
        var at = all.FindIndex(c => c.Id == connection.Id);
        var was = at >= 0 ? all[at] : null;
        if (at >= 0) all[at] = connection.Copy();
        else all.Add(connection.Copy());
        // The password first: who hears of the change may connect.
        var before = password is null ? null : Password(connection.Id);
        if (password is not null) SetPassword(connection.Id, password);
        if (Save(repo)) return true;
        if (was is not null) all[at] = was;
        else all.RemoveAll(c => c.Id == connection.Id);
        if (password is not null) SetPassword(connection.Id, before);
        return false;
    }

    /// <summary>Removes a connection and its password; configurations that used it need another.</summary>
    public void RemoveConnection(string repo, string id)
    {
        var runs = For(repo);
        runs.Connections.RemoveAll(c => c.Id == id);
        SetPassword(id, null);
        Save(repo);
    }
}
