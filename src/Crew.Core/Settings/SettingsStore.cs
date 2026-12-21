using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crew.Core.Settings;

public class SettingsStore(string path)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new HhMmTimeOnlyConverter() },
    };

    public string Path { get; } = path;

    /// <summary>Settings Crew removed on purpose: not kept with the ones this build doesn't know.</summary>
    private static readonly string[] Retired = ["feedColumns"];

    /// <summary>The saved settings (the defaults when there are none), with Crew's default Inbox rules added once.</summary>
    public CrewSettings Load()
    {
        var s = Read();
        s.AddDefaultRules();
        Board.HomeViews.AddBuiltIn(s);
        return s;
    }

    private CrewSettings Read()
    {
        if (!File.Exists(Path)) return new CrewSettings();
        try
        {
            var s = JsonSerializer.Deserialize<CrewSettings>(File.ReadAllText(Path), Json);
            if (s is null) throw new JsonException("settings file is null");
            s.MigrateGitRepos();
            ProjectCommand.UniqueIds(s.ProjectCommands ??= []); // the Settings page's save merges them by id
            foreach (var name in Retired) s.Unknown?.Remove(name);
            return s;
        }
        catch (Exception)
        {
            // Any bad value (malformed JSON, a time that isn't HH:mm, a null where a list belongs, an unreadable
            // file ...) must not stop Crew from starting: move the file aside and start from the defaults.
            MoveAside();
            return new CrewSettings();
        }
    }

    // Best effort: a locked file can't be copied or deleted, and that must not throw out of Load either.
    private void MoveAside()
    {
        try
        {
            var bad = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!, "settings.bad.json");
            File.Copy(Path, bad, overwrite: true);
        }
        catch (Exception) { }
        try { File.Delete(Path); } catch (Exception) { }
    }

    // Saves are serialized, and each one writes its own temp file, so two saves at once can't collide.
    private static readonly object SaveLock = new();

    public void Save(CrewSettings s)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        var json = JsonSerializer.Serialize(s, Json);
        lock (SaveLock)
        {
            var tmp = $"{Path}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tmp, json);
                File.Move(tmp, Path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
            }
        }
    }

    private sealed class HhMmTimeOnlyConverter : JsonConverter<TimeOnly>
    {
        public override TimeOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            TimeOnly.ParseExact(reader.GetString()!, "HH:mm", CultureInfo.InvariantCulture);

        public override void Write(Utf8JsonWriter writer, TimeOnly value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("HH:mm", CultureInfo.InvariantCulture));
    }
}
