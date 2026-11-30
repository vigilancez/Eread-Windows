using System.Text;

namespace EreadWindows.Core.Diagnostics;

/// <summary>
/// Lightweight, privacy-safe local crash logger for public releases.
/// Records only timestamps, app/OS version, source tag, and exception stack traces
/// (never PDF content, file paths, or lookup history) with automatic size rotation.
/// </summary>
public static class CrashLogger
{
    public const long MaxLogBytes = 512 * 1024;
    private static readonly object WriteLock = new();

    public static void Log(string logFilePath, string source, object? exceptionObject, string? appVersion = null)
    {
        if (string.IsNullOrWhiteSpace(logFilePath) || exceptionObject is null)
        {
            return;
        }

        try
        {
            var sb = new StringBuilder(512);
            sb.Append('[')
              .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"))
              .Append("] [")
              .Append(string.IsNullOrWhiteSpace(source) ? "Unhandled" : source)
              .Append(']');

            if (!string.IsNullOrWhiteSpace(appVersion))
            {
                sb.Append(" [v").Append(appVersion).Append(']');
            }

            sb.Append(" [OS: ").Append(Environment.OSVersion).Append(']')
              .AppendLine();

            if (exceptionObject is Exception ex)
            {
                sb.AppendLine(ex.ToString());
            }
            else
            {
                sb.AppendLine(exceptionObject.ToString());
            }

            sb.AppendLine("------------------------------------------------------------");

            lock (WriteLock)
            {
                string? dir = Path.GetDirectoryName(logFilePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                RotateIfOversized(logFilePath, MaxLogBytes);
                File.AppendAllText(logFilePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        catch
        {
            // Never throw from a crash logger
        }
    }

    public static void RotateIfOversized(string logFilePath, long maxBytes)
    {
        if (!File.Exists(logFilePath))
        {
            return;
        }

        var info = new FileInfo(logFilePath);
        if (info.Length < maxBytes)
        {
            return;
        }

        string backupPath = logFilePath + ".1";
        File.Move(logFilePath, backupPath, overwrite: true);
    }
}

