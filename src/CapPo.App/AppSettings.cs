using System.Text.Json;
using System.Text.Json.Serialization;

namespace CapPo.App;

public enum RunMode
{
    /// <summary>In the notification area all the time, watching for network changes.</summary>
    AlwaysRunning,
    /// <summary>Started by Windows when a network connects (and now and then), only long enough to check.</summary>
    OnDemand,
}

/// <summary>CapPo's preferences, in settings.json in <see cref="AppInfo.DataDirectory"/>.</summary>
public sealed class AppSettings
{
    /// <summary>
    /// The choices for <see cref="RecheckMinutes"/>. The Store build starts at 15, because its background task timer
    /// (On demand mode) won't run more often; the GitHub build's scheduled task can.
    /// </summary>
#if STORE_BUILD
    public static readonly int[] RecheckChoices = [15, 20, 30, 60];
#else
    public static readonly int[] RecheckChoices = [5, 15, 20, 30, 60];
#endif

    private static string FilePath => Path.Combine(AppInfo.DataDirectory, "settings.json");

    [JsonConverter(typeof(JsonStringEnumConverter<RunMode>))]
    public RunMode Mode { get; set; } = RunMode.AlwaysRunning;

    /// <summary>In Always running mode, start in the notification area at sign-in.</summary>
    public bool LaunchAtLogin { get; set; } = true;

    /// <summary>
    /// How often to check again while online, for portals that capture you again when a session expires.
    /// </summary>
    public int RecheckMinutes { get; set; } = 20;

    /// <summary>
    /// The sign-in window offers to save what's typed on sign-in pages (airline and hotel accounts) and fills it in next
    /// time. Off: it offers nothing, and deletes what it saved the next time it opens.
    /// </summary>
    public bool SavePasswords { get; set; } = true;

    /// <summary>The choices for <see cref="SignInCloseSeconds"/>; 0 keeps the window open.</summary>
    public static readonly int[] SignInCloseChoices = [5, 10, 30, 0];

    /// <summary>
    /// Once online, the sign-in window says so and closes this many seconds later, unless kept open. 0: it stays open,
    /// offering to close.
    /// </summary>
    public int SignInCloseSeconds { get; set; } = 5;

    /// <summary>GitHub build: CapPo has made its Start menu shortcut, so one missing now was deleted by the user.</summary>
    public bool StartMenuShortcutMade { get; set; }

    [JsonIgnore]
    public TimeSpan RecheckInterval => TimeSpan.FromMinutes(RecheckMinutes);

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath)
                && JsonSerializer.Deserialize(File.ReadAllText(FilePath), SettingsJson.Default.AppSettings) is { } loaded)
            {
                // E.g. 5 minutes saved by a build that offered it.
                loaded.RecheckMinutes = Math.Max(loaded.RecheckMinutes, RecheckChoices[0]);
                if (Array.IndexOf(SignInCloseChoices, loaded.SignInCloseSeconds) < 0)
                    loaded.SignInCloseSeconds = SignInCloseChoices[0];
                return loaded;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Error(ex, "Couldn't read settings; using the defaults");
        }
        return new();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, SettingsJson.Default.AppSettings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error(ex, "Couldn't save settings");
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
