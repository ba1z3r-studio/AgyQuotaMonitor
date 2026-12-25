using System;
using System.Reflection;

namespace AgyQuotaMonitor.App;

internal static class AppVersionInfo
{
    private static readonly Version FallbackVersion = new(1, 3, 1);

    public static Version CurrentVersion { get; } = ResolveVersion();

    public static string DisplayVersion { get; } =
        $"{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

    private static Version ResolveVersion()
    {
        var raw = Assembly.GetExecutingAssembly().GetName().Version;
        if (raw is null || (raw.Major == 0 && raw.Minor == 0 && raw.Build <= 0))
        {
            return FallbackVersion;
        }

        return new Version(raw.Major, raw.Minor, Math.Max(0, raw.Build));
    }
}
