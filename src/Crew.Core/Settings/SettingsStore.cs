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

    public CrewSettings Load()
    {
        if (!File.Exists(Path)) return new CrewSettings();
        try
        {
            var s = JsonSerializer.Deserialize<CrewSettings>(File.ReadAllText(Path), Json);
            if (s is null) throw new JsonException("settings file is null");
            s.MigrateGitRepos();
            return s;
        }
        catch (JsonException)
        {
            var bad = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, "settings.bad.json");
            File.Copy(Path, bad, overwrite: true);
            File.Delete(Path);
            return new CrewSettings();
        }
    }

    public void Save(CrewSettings s)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
        File.Move(tmp, Path, overwrite: true);
    }

    private sealed class HhMmTimeOnlyConverter : JsonConverter<TimeOnly>
    {
        public override TimeOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            TimeOnly.ParseExact(reader.GetString()!, "HH:mm", CultureInfo.InvariantCulture);

        public override void Write(Utf8JsonWriter writer, TimeOnly value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("HH:mm", CultureInfo.InvariantCulture));
    }
}
