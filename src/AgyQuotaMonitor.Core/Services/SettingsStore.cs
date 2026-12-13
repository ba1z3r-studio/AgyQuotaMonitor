using System.Text.Json;
using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.Core.Services;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _settingsPath;
    private readonly string _cachePath;

    public SettingsStore(string? baseDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgyQuotaMonitor")
            : baseDirectory;

        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
        _cachePath = Path.Combine(dir, "cache.json");
    }

    public AppSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(_settingsPath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            return (loaded ?? new AppSettings()).Normalize();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        var normalized = settings.Normalize();
        var json = JsonSerializer.Serialize(normalized, JsonOptions);
        WriteAtomic(_settingsPath, json);
    }

    public QuotaSnapshot? LoadCachedSnapshot()
    {
        try
        {
            if (!File.Exists(_cachePath))
            {
                return null;
            }

            var json = File.ReadAllText(_cachePath);
            return JsonSerializer.Deserialize<QuotaSnapshot>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public void SaveCachedSnapshot(QuotaSnapshot snapshot)
    {
        try
        {
            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            WriteAtomic(_cachePath, json);
        }
        catch
        {
            // Cache write failures should never break monitoring
        }
    }

    private static void WriteAtomic(string targetPath, string content)
    {
        var dir = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $"{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        File.WriteAllText(tempPath, content);
        File.Move(tempPath, targetPath, overwrite: true);
    }
}
