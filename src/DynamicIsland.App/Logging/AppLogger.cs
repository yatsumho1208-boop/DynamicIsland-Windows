using System.IO;

namespace DynamicIsland.App.Logging;

public static class AppLogger
{
    private static readonly object LockObj = new();
    private static readonly string LogDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "DynamicIsland",
        "logs");
    private static readonly string LogFile = Path.Combine(LogDir, "app.log");

    public static string LogFilePath => LogFile;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (LockObj)
            {
                Directory.CreateDirectory(LogDir);
                if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 1024 * 1024)
                {
                    var archive = LogFile + ".old";
                    if (File.Exists(archive)) File.Delete(archive);
                    File.Move(LogFile, archive);
                }

                var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";
                File.AppendAllText(LogFile, line);
            }
        }
        catch
        {
            // Never crash on logging failure.
        }
    }
}
