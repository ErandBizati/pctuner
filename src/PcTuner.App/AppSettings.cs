using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace PcTuner.App;

/// <summary>The user's preferences, kept in <c>%LOCALAPPDATA%\PcTuner\settings.json</c>.</summary>
public sealed class AppSettings
{
    // Beside the rest of the app's data, so a test copy with a data folder of its own also has settings of its own.
    private static string FilePath => PcTuner.Core.Store.DataFolder.PathOf("settings.json");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public MotionMode Motion { get; set; } = MotionMode.WhileFocused;

    /// <summary>Which motion profile to use, by its id. An id this build does not know falls back to the default.</summary>
    public string MotionStyle { get; set; } = MotionProfile.Default.Id;

    /// <summary>How the dashboard and its drawing look: the Customize panel.</summary>
    public CockpitSettings Cockpit { get; set; } = new();

    /// <summary>Loads saved preferences. A missing or unreadable file means defaults: preferences must never stop the app starting.</summary>
    public static AppSettings Load()
    {
        try
        {
            return File.Exists(FilePath) ? Read(File.ReadAllText(FilePath)) : new AppSettings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    /// <summary>Reads preferences from their text. Looks that cannot be read cost the looks, not the preferences beside them.</summary>
    internal static AppSettings Read(string text)
    {
        AppSettings? read;
        try
        {
            read = JsonSerializer.Deserialize<AppSettings>(text, Json);
        }
        catch (JsonException) when (JsonNode.Parse(text) is JsonObject all && all.Remove("cockpit"))
        {
            read = all.Deserialize<AppSettings>(Json);
        }
        read ??= new AppSettings();
        read.Cockpit ??= new CockpitSettings();
        return read;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }
}
