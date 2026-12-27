using System.Text.RegularExpressions;
using Crew.Core.Runs;

namespace Crew.Core.Phone;

/// <summary>
/// The secrets a project keeps in its own .env files, whether or not its settings name them: what a phone must never be
/// shown, wherever it's written again (a log, a diff, a file). Only values that look like one, so ordinary words stay.
/// </summary>
public static partial class PhoneSecrets
{
    private const int Folders = 400;
    private const long FileMax = 256 * 1024;

    /// <summary>From the files at the repository's top and up to two folders down; what can't be read has none.</summary>
    public static IReadOnlyList<string> Of(string repo)
    {
        var values = new HashSet<string>(StringComparer.Ordinal);
        var left = new Queue<(string Folder, int Depth)>([(repo, 0)]);
        for (var n = 0; n < Folders && left.TryDequeue(out var at); n++)
        {
            try
            {
                foreach (var file in new DirectoryInfo(at.Folder).EnumerateFiles(".env*"))
                {
                    if (file.Length > FileMax || Example().IsMatch(file.Name)) continue;
                    foreach (var (key, value) in EnvFile.Parse(File.ReadAllText(file.FullName))) if (IsSecret(key, value)) values.Add(value);
                }
                if (at.Depth == 2) continue;
                foreach (var d in new DirectoryInfo(at.Folder).EnumerateDirectories())
                    if (!d.Name.StartsWith('.') && !Skipped.Contains(d.Name) && (d.Attributes & FileAttributes.ReparsePoint) == 0) left.Enqueue((d.FullName, at.Depth + 1));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return [.. values];
    }

    private static readonly HashSet<string> Skipped = new(["node_modules", "venv", "bin", "obj", "dist", "build", "target", "__pycache__"], StringComparer.OrdinalIgnoreCase);

    /// <summary>By its name (API_KEY, DB_PASSWORD), an address with a password in it, or a long mix of letters and digits.</summary>
    public static bool IsSecret(string key, string value) =>
        value.Length >= 6 && !Plain().IsMatch(value) && (Named().IsMatch(key) || WithPassword().IsMatch(value) || Mixed().IsMatch(value));

    [GeneratedRegex(@"\.(?:example|sample|template|dist)\z", RegexOptions.IgnoreCase)]
    private static partial Regex Example();

    [GeneratedRegex(@"\A(?:true|false|\d{1,9}|localhost(?::\d+)?|development|production|staging|changeme)\z", RegexOptions.IgnoreCase)]
    private static partial Regex Plain();

    [GeneratedRegex(@"KEY|TOKEN|SECRET|PASS|PWD|CREDENTIAL|AUTH|DSN|PRIVATE|SALT|CONNECTION_?STRING", RegexOptions.IgnoreCase)]
    private static partial Regex Named();

    [GeneratedRegex(@"\A[a-z][a-z0-9+.-]*://[^/\s:@]*:[^/\s@]+@", RegexOptions.IgnoreCase)]
    private static partial Regex WithPassword();

    [GeneratedRegex(@"\A(?=[^\s]*[A-Za-z])(?=[^\s]*\d)[A-Za-z0-9_\-+/=]{20,}\z")]
    private static partial Regex Mixed();
}
