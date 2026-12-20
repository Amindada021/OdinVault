using System.IO;
using System.Text.Json;

namespace OdinVault.Manager.Wpf.Services;

internal sealed record ManagerSettings(
    bool StartMinimizedToTray = false,
    bool MinimizeToTray = true,
    bool ShowTrayNotifications = true,
    bool CheckForUpdatesOnStart = true,
    string Theme = "Light",
    string Language = "fa");

internal sealed class ManagerSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string path;

    public ManagerSettingsStore()
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OdinVault");
        path = Path.Combine(directory, "manager-settings.json");
    }

    private ManagerSettings Read()
    {
        if (!File.Exists(path)) return new ManagerSettings();
        var value = JsonSerializer.Deserialize<ManagerSettings>(File.ReadAllText(path), JsonOptions)
            ?? throw new JsonException("Invalid manager settings.");
        return value with { Theme = value.Theme ?? "Light", Language = value.Language ?? "fa" };
    }

    public ManagerSettings Load()
    {
        try { return Read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new ManagerSettings();
        }
    }

    public void Save(ManagerSettings settings)
    {
        // Never replace an unreadable settings file with fallback defaults.
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try { _ = Read(); }
        catch (JsonException ex)
        {
            throw new InvalidDataException(settings.Language == "en"
                ? $"Check the existing settings file before saving. It was not overwritten. {path}"
                : $"فایل تنظیمات خوانده نشد و بازنویسی نشد. آن را بررسی کنید. {path}", ex);
        }
        var normalizedTheme = settings.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase)
            ? "Dark"
            : "Light";

        var normalizedLanguage = settings.Language.Equals("en", StringComparison.OrdinalIgnoreCase)
            ? "en"
            : "fa";

        var normalized = settings with
        {
            Theme = normalizedTheme,
            Language = normalizedLanguage
        };
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(normalized, JsonOptions));
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(tempPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
