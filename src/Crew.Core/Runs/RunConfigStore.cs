using Crew.Core.Settings;
using Crew.Core.Sql;

namespace Crew.Core.Runs;

/// <summary>
/// Where run configurations and database connections are kept: one JSON file in Crew's local state
/// (run-configs.json, by repo folder), never in the repo. Database passwords are never in it: they go to the
/// credential locker (<see cref="ISecretStore"/>) under <see cref="SecretName"/>, keyed by the connection.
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

    /// <summary>Removes a connection and its password; configurations that used it need another.</summary>
    public void RemoveConnection(string repo, string id)
    {
        var runs = For(repo);
        runs.Connections.RemoveAll(c => c.Id == id);
        SetPassword(id, null);
        Save(repo);
    }
}
