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
    private readonly object _ioLock = new();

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
        lock (_ioLock)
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
    }

    public void SaveSettings(AppSettings settings)
    {
        var normalized = settings.Normalize();
        var json = JsonSerializer.Serialize(normalized, JsonOptions);
        lock (_ioLock)
        {
            AtomicFileWriter.WriteAllTextAtomic(_settingsPath, json);
        }
    }

    public QuotaSnapshot? LoadCachedSnapshot()
    {
        lock (_ioLock)
        {
            try
            {
                if (!File.Exists(_cachePath))
                {
                    return null;
                }

                var json = File.ReadAllText(_cachePath);
                var snapshot = JsonSerializer.Deserialize<QuotaSnapshot>(json, JsonOptions);
                return IsValidSnapshot(snapshot) ? snapshot : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public void SaveCachedSnapshot(QuotaSnapshot snapshot)
    {
        try
        {
            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            lock (_ioLock)
            {
                AtomicFileWriter.WriteAllTextAtomic(_cachePath, json);
            }
        }
        catch
        {
            // Cache write failures should never break monitoring
        }
    }

    private static bool IsValidSnapshot(QuotaSnapshot? snapshot)
    {
        if (snapshot?.Groups is null)
        {
            return false;
        }

        foreach (var group in snapshot.Groups)
        {
            if (group is null || group.Name is null || group.Buckets is null)
            {
                return false;
            }

            foreach (var bucket in group.Buckets)
            {
                if (bucket is null ||
                    string.IsNullOrWhiteSpace(bucket.Id) ||
                    string.IsNullOrWhiteSpace(bucket.Name) ||
                    string.IsNullOrWhiteSpace(bucket.Window) ||
                    !double.IsFinite(bucket.RemainingFraction))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
