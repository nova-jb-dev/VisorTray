using System.IO;
using Microsoft.Win32;
using VisorTray.Core.Settings;

namespace VisorTray.Services;

internal static class StartupRegistrationService
{
    private const string AppValueName = "VisorTray";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public static bool IsPackagedExe()
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        if (!Path.GetFileName(exePath).Equals("VisorTray.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !exePath.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) &&
               !exePath.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsEnabledInWindowsStartup()
    {
        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            string? cmd = runKey?.GetValue(AppValueName) as string;
            if (string.IsNullOrWhiteSpace(cmd))
            {
                return false;
            }

            using var approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedKeyPath, writable: false);
            if (approvedKey?.GetValue(AppValueName) is byte[] bytes && bytes.Length > 0)
            {
                // Even first byte (0x02 / 0x06) = Enabled; odd (0x03 / 0x07) = Disabled in Task Manager
                return (bytes[0] & 0x01) == 0;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void SetStartupEnabled(bool enabled)
    {
        try
        {
            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath) ||
                    !Path.GetFileName(exePath).Equals("VisorTray.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                using var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath);
                runKey?.SetValue(AppValueName, $"\"{exePath}\" --startup", RegistryValueKind.String);

                using var approvedKey = Registry.CurrentUser.CreateSubKey(StartupApprovedKeyPath);
                var enabledBytes = new byte[12];
                enabledBytes[0] = 0x02;
                approvedKey?.SetValue(AppValueName, enabledBytes, RegistryValueKind.Binary);
            }
            else
            {
                using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                runKey?.DeleteValue(AppValueName, throwOnMissingValue: false);

                using var approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedKeyPath, writable: true);
                approvedKey?.DeleteValue(AppValueName, throwOnMissingValue: false);
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Startup.Set", ex);
        }
    }

    public static void SyncFromSettings(VisorSettings settings)
    {
        if (!IsPackagedExe())
        {
            return;
        }

        if (settings.StartWithWindows)
        {
            // Keep Run path updated if user moved VisorTray.exe
            SetStartupEnabled(true);
        }
        else if (IsEnabledInWindowsStartup())
        {
            // If installer enabled startup before settings existed, reflect it cleanly
            settings.StartWithWindows = true;
        }
    }
}
