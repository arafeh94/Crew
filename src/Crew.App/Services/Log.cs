namespace Crew.App.Services;

/// <summary>Errors only, to LocalState\crew.log (kept under 1 MB). Never logs secrets.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string FilePath => Path.Combine(Paths.LocalState, "crew.log");

    public static void Error(string where, Exception ex) => Write($"{where}: {ex}");

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                var f = new FileInfo(FilePath);
                if (f.Exists && f.Length > 1_000_000) f.Delete();
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
    }
}
