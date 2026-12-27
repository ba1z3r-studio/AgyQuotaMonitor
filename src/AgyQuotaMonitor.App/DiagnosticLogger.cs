using System;
using System.IO;
using System.Text;

namespace AgyQuotaMonitor.App;

internal static class DiagnosticLogger
{
    private const long MaxLogBytes = 262_144; // 256 KB
    private static readonly object WriteLock = new();

    private static string _logDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AgyQuotaMonitor");

    public static void ConfigureDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        lock (WriteLock)
        {
            _logDirectory = directory;
        }
    }

    public static string CurrentLogPath
    {
        get
        {
            lock (WriteLock)
            {
                return Path.Combine(_logDirectory, "diagnostics.log");
            }
        }
    }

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
              .AppendLine(exception.ToString())
              .AppendLine();

            lock (WriteLock)
            {
                Directory.CreateDirectory(_logDirectory);
                var logPath = Path.Combine(_logDirectory, "diagnostics.log");
                var rotatedLogPath = Path.Combine(_logDirectory, "diagnostics.log.1");

                if (File.Exists(logPath))
                {
                    var info = new FileInfo(logPath);
                    if (info.Length > MaxLogBytes)
                    {
                        File.Move(logPath, rotatedLogPath, overwrite: true);
                    }
                }

                File.AppendAllText(logPath, sb.ToString(), new UTF8Encoding(false));
            }
        }
        catch
        {
            // Logging must never crash the application.
        }
    }
}
