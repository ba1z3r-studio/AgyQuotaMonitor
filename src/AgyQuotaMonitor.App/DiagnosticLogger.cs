using System;
using System.IO;
using System.Text;

namespace AgyQuotaMonitor.App;

internal static class DiagnosticLogger
{
    private const long MaxLogBytes = 262_144; // 256 KB
    private static readonly object WriteLock = new();

    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AgyQuotaMonitor");

    private static readonly string LogPath = Path.Combine(LogDirectory, "diagnostics.log");
    private static readonly string RotatedLogPath = Path.Combine(LogDirectory, "diagnostics.log.1");

    public static void LogException(string source, Exception? exception)
    {
        if (exception is null)
        {
            return;
        }

        try
        {
            var sb = new StringBuilder();
            sb.Append('[')
              .Append(DateTimeOffset.UtcNow.ToString("O"))
              .Append("] [")
              .Append(source)
              .Append("] ")
              .Append(exception.GetType().FullName)
              .Append(": ")
              .AppendLine(exception.Message);

            if (!string.IsNullOrWhiteSpace(exception.StackTrace))
            {
                sb.AppendLine(exception.StackTrace);
            }

            sb.AppendLine();

            lock (WriteLock)
            {
                Directory.CreateDirectory(LogDirectory);

                if (File.Exists(LogPath))
                {
                    var info = new FileInfo(LogPath);
                    if (info.Length > MaxLogBytes)
                    {
                        File.Move(LogPath, RotatedLogPath, overwrite: true);
                    }
                }

                File.AppendAllText(LogPath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never crash the application.
        }
    }
}
