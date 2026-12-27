using System;
using System.Windows;
using AgyQuotaMonitor.Core.Models;
using Microsoft.Win32;

namespace AgyQuotaMonitor.App.Theme;

internal sealed class ThemeManager : IDisposable
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private ResourceDictionary? _activeThemeDict;
    private volatile ThemePreference _preference = ThemePreference.System;
    private volatile bool _disposed;

    public event EventHandler<bool>? ThemeApplied;

    public bool IsDarkActive { get; private set; } = true;

    public ThemeManager()
    {
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public void ApplyTheme(ThemePreference preference)
    {
        _preference = preference;
        var useDark = preference switch
        {
            ThemePreference.Dark => true,
            ThemePreference.Light => false,
            _ => IsSystemDarkMode()
        };

        var uri = new Uri(
            useDark ? "pack://application:,,,/Theme/DarkTheme.xaml" : "pack://application:,,,/Theme/LightTheme.xaml",
            UriKind.Absolute);

        var newDict = new ResourceDictionary { Source = uri };
        var merged = Application.Current.Resources.MergedDictionaries;

        if (_activeThemeDict is not null)
        {
            var idx = merged.IndexOf(_activeThemeDict);
            if (idx >= 0)
            {
                merged[idx] = newDict;
            }
            else
            {
                merged.Insert(0, newDict);
            }
        }
        else
        {
            var replaced = false;
            for (var i = 0; i < merged.Count; i++)
            {
                var src = merged[i].Source?.OriginalString;
                if (src is not null &&
                    (src.EndsWith("Theme/DarkTheme.xaml", StringComparison.OrdinalIgnoreCase) ||
                     src.EndsWith("Theme/LightTheme.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    merged[i] = newDict;
                    replaced = true;
                    break;
                }
            }

            if (!replaced)
            {
                merged.Insert(0, newDict);
            }
        }

        _activeThemeDict = newDict;
        IsDarkActive = useDark;
        ThemeApplied?.Invoke(this, useDark);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed || _preference != ThemePreference.System)
        {
            return;
        }

        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (_disposed || _preference != ThemePreference.System || Application.Current is null)
                {
                    return;
                }

                ApplyTheme(ThemePreference.System);
            });
        }
    }

    private static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            var val = key?.GetValue("AppsUseLightTheme");
            if (val is int intVal)
            {
                return intVal == 0;
            }
        }
        catch
        {
            // Default to dark if registry read fails
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }
}
