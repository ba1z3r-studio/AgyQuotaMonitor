using System;
using System.IO;
using Microsoft.Win32;

namespace AgyQuotaMonitor.App.Interop;

internal static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string AppValueName = "AgyQuotaMonitor";

    public static bool IsEnabled()
    {
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var val = runKey?.GetValue(AppValueName) as string;
            if (string.IsNullOrWhiteSpace(val))
            {
                return false;
            }

            if (IsDisabledInTaskManager())
            {
                return false;
            }

            return MatchesExecutablePath(val, Environment.ProcessPath);
        }
        catch
        {
            return false;
        }
    }

    public static void RefreshPathIfMoved()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || IsHostRuntimePath(exePath))
            {
                return;
            }

            using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            var val = runKey?.GetValue(AppValueName) as string;
            if (string.IsNullOrWhiteSpace(val) || IsDisabledInTaskManager())
            {
                return;
            }

            var cleaned = UnquotePath(val);
            if (!MatchesExecutablePath(val, exePath) &&
                string.Equals(Path.GetFileName(cleaned), "AgyQuotaMonitor.exe", StringComparison.OrdinalIgnoreCase))
            {
                runKey!.SetValue(AppValueName, $"\"{exePath}\"", RegistryValueKind.String);
            }
        }
        catch
        {
            // Ignore best-effort startup path repair errors
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return false;
            }

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath) || IsHostRuntimePath(exePath))
                {
                    return false;
                }
                key.SetValue(AppValueName, $"\"{exePath}\"", RegistryValueKind.String);
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool MatchesExecutablePath(string? registryValue, string? currentExePath)
    {
        if (string.IsNullOrWhiteSpace(registryValue) || string.IsNullOrWhiteSpace(currentExePath))
        {
            return false;
        }

        try
        {
            var regFull = Path.GetFullPath(UnquotePath(registryValue));
            var curFull = Path.GetFullPath(currentExePath.Trim());
            return string.Equals(regFull, curFull, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsDisabledByStartupApproved(byte[]? approvedBytes)
    {
        // Windows stores 0x02/0x06 when enabled and 0x03/0x07 when disabled in byte 0.
        return approvedBytes is { Length: >= 1 } && (approvedBytes[0] & 0x01) != 0;
    }

    private static bool IsDisabledInTaskManager()
    {
        try
        {
            using var approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedKeyPath, writable: false);
            var raw = approvedKey?.GetValue(AppValueName) as byte[];
            return IsDisabledByStartupApproved(raw);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsHostRuntimePath(string path)
    {
        var name = Path.GetFileName(path);
        return string.Equals(name, "dotnet.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static string UnquotePath(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('"'))
        {
            var closing = trimmed.IndexOf('"', 1);
            if (closing > 1)
            {
                return trimmed[1..closing];
            }
        }

        return trimmed.Trim('"').Trim();
    }
}
