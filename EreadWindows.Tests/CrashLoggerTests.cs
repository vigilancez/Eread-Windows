using EreadWindows.Core.Diagnostics;
using Xunit;

namespace EreadWindows.Tests;

public class CrashLoggerTests
{
    [Fact]
    public void Log_CreatesLogFileAndAppendsExceptionDetails()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "EreadCrashLoggerTest_" + Guid.NewGuid().ToString("N"));
        string logPath = Path.Combine(tempDir, "logs", "crash.log");

        try
        {
            CrashLogger.Log(logPath, "TestSource", new InvalidOperationException("Boom test"), "1.0.0");

            Assert.True(File.Exists(logPath));
            string content = File.ReadAllText(logPath);
            Assert.Contains("[TestSource]", content);
            Assert.Contains("[v1.0.0]", content);
            Assert.Contains("InvalidOperationException", content);
            Assert.Contains("Boom test", content);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void RotateIfOversized_MovesLargeLogToBackup()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "EreadCrashRotateTest_" + Guid.NewGuid().ToString("N"));
        string logPath = Path.Combine(tempDir, "crash.log");

        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(logPath, new string('A', 2048));

            CrashLogger.RotateIfOversized(logPath, maxBytes: 1024);

            Assert.False(File.Exists(logPath));
            Assert.True(File.Exists(logPath + ".1"));
            Assert.Equal(2048, new FileInfo(logPath + ".1").Length);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}

