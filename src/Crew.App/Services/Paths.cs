namespace Crew.App.Services;

public static class Paths
{
    public static string LocalState { get; } = Resolve();
    public static string Settings => Path.Combine(LocalState, "settings.json");
    public static string Db => Path.Combine(LocalState, "crew.db");

    private static string Resolve()
    {
        try
        {
            return Windows.Storage.ApplicationData.Current.LocalFolder.Path; // packaged
        }
        catch (InvalidOperationException)
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Crew");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
