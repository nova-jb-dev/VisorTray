using System.IO;

namespace VisorTray.Services;

internal static class CrashLogger
{
    public static string LogFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VisorTray",
        "crash.log");

    public static void Log(string source, Exception exception)
    {
        try
        {
            string? dir = Path.GetDirectoryName(LogFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string entry = $"[{DateTimeOffset.Now:O}] [{source}] {exception}{Environment.NewLine}{new string('-', 72)}{Environment.NewLine}";
            File.AppendAllText(LogFilePath, entry);
        }
        catch
        {
            // Never throw from the crash logger
        }
    }
}
