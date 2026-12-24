using System.Text.Json;

namespace CanAcq.App.Services;

/// <summary>Preferences of this computer, kept apart from project files.</summary>
public sealed record AppSettings
{
    public string Theme { get; init; } = "Light";
    public IReadOnlyList<string> RecentProjects { get; init; } = [];

    private static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CANAcqStudio", "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new AppSettings(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Preferences are not worth an error message. */ }
    }

    public AppSettings WithRecent(string path) =>
        this with { RecentProjects = [path, .. RecentProjects.Where(p => p != path).Take(7)] };
}
