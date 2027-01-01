using System.Diagnostics;
using System.IO;
using VisorTray.Core.Updates;

namespace VisorTray.Services;

/// <summary>
/// Distinguishes installed copies from portable/source runs, opens release pages,
/// and launches the verified Inno Setup installer silently into the current install folder.
/// </summary>
internal static class UpdateInstallService
{
    /// <summary>
    /// Detects an Inno Setup installed copy by checking for the uninstaller executable
    /// alongside the running VisorTray.exe. Portable .exe and source builds return false.
    /// </summary>
    public static bool IsInstalledCopy()
    {
        try
        {
            string? installDir = GetCurrentInstallDirectory();
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            {
                return false;
            }

            return Directory.EnumerateFiles(installDir, "unins*.exe").Any();
        }
        catch
        {
            return false;
        }
    }

    public static string? GetCurrentInstallDirectory()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            string? dir = Path.GetDirectoryName(processPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                return dir.TrimEnd('\\', '/');
            }
        }

        return AppContext.BaseDirectory?.TrimEnd('\\', '/');
    }

    public static void OpenReleasePage(UpdateAvailability update)
    {
        try
        {
            bool allowed = string.Equals(update.ReleasePageUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                           (UpdateBuildConfig.IsTestOverrideBuild &&
                            string.Equals(update.ReleasePageUrl.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                            update.ReleasePageUrl.IsLoopback);
            if (!allowed)
            {
                return;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = update.ReleasePageUrl.AbsoluteUri,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Updates.OpenReleasePage", ex);
        }
    }

    /// <summary>
    /// Starts the verified Inno Setup installer silently against the current install folder
    /// (preserving paths with spaces) with our custom /VISORTRAY_AUTOUPDATE=1 switch so it
    /// waits up to 30 seconds for VisorTray to close cleanly and re-opens the new version.
    /// </summary>
    public static bool LaunchSilentInstaller(string verifiedInstallerPath)
    {
        try
        {
            string? installDir = GetCurrentInstallDirectory();
            if (string.IsNullOrWhiteSpace(verifiedInstallerPath) ||
                !File.Exists(verifiedInstallerPath) ||
                string.IsNullOrWhiteSpace(installDir))
            {
                return false;
            }

            string args = BuildSilentInstallerArguments(installDir);
            Process? proc = Process.Start(new ProcessStartInfo
            {
                FileName = verifiedInstallerPath,
                Arguments = args,
                UseShellExecute = true
            });

            return proc is not null;
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Updates.LaunchInstaller", ex);
            return false;
        }
    }

    public static string BuildSilentInstallerArguments(string installDirectory)
    {
        string cleanDir = installDirectory.Trim().TrimEnd('\\');
        return $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /DIR=\"{cleanDir}\" /VISORTRAY_AUTOUPDATE=1";
    }
}
