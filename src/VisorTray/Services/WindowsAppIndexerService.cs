using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using VisorTray.Core.Omnisearch;

namespace VisorTray.Services;

/// <summary>
/// Fast, 100% local Windows application indexer combining Start Menu shortcuts (.lnk)
/// and shell:AppsFolder (UWP/MSIX apps). Lazy-loads on a background STA thread and caches
/// in memory for ~0% idle CPU.
/// </summary>
internal sealed class WindowsAppIndexerService
{
    private static readonly string[] IgnoredNameTokens =
    [
        "uninstall",
        "readme",
        "release notes",
        "license",
        "documentation",
        "website",
        "manual",
        "help",
        "visit "
    ];

    private readonly object _gate = new();
    private IReadOnlyList<InstalledAppEntry> _cachedApps = Array.Empty<InstalledAppEntry>();
    private DateTimeOffset _lastIndexedUtc = DateTimeOffset.MinValue;
    private Task<IReadOnlyList<InstalledAppEntry>>? _inFlightTask;

    public IReadOnlyList<InstalledAppEntry> CachedApps
    {
        get
        {
            lock (_gate)
            {
                return _cachedApps;
            }
        }
    }

    public Task<IReadOnlyList<InstalledAppEntry>> EnsureIndexedAsync(bool forceRefresh = false)
    {
        lock (_gate)
        {
            bool isFresh = _cachedApps.Count > 0 &&
                           (DateTimeOffset.UtcNow - _lastIndexedUtc) < TimeSpan.FromMinutes(30);

            if (!forceRefresh && isFresh)
            {
                return Task.FromResult(_cachedApps);
            }

            if (_inFlightTask is not null && !_inFlightTask.IsCompleted)
            {
                return _inFlightTask;
            }

            _inFlightTask = RunStaIndexAsync();
            return _inFlightTask;
        }
    }

    public static bool Launch(string launchTarget, bool isAppUserModelId)
    {
        if (string.IsNullOrWhiteSpace(launchTarget))
        {
            return false;
        }

        try
        {
            if (isAppUserModelId)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"shell:AppsFolder\\{launchTarget}",
                    UseShellExecute = true
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = launchTarget,
                    UseShellExecute = true
                });
            }

            return true;
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Omnisearch.LaunchApp", ex);
            return false;
        }
    }

    private Task<IReadOnlyList<InstalledAppEntry>> RunStaIndexAsync()
    {
        var tcs = new TaskCompletionSource<IReadOnlyList<InstalledAppEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                IReadOnlyList<InstalledAppEntry> indexed = BuildIndexOnStaThread();
                lock (_gate)
                {
                    _cachedApps = indexed;
                    _lastIndexedUtc = DateTimeOffset.UtcNow;
                }

                tcs.TrySetResult(indexed);
            }
            catch (Exception ex)
            {
                CrashLogger.Log("Omnisearch.AppIndex", ex);
                tcs.TrySetResult(CachedApps);
            }
        })
        {
            Name = "VisorTray.AppIndexer",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        return tcs.Task;
    }

    private static IReadOnlyList<InstalledAppEntry> BuildIndexOnStaThread()
    {
        var byName = new Dictionary<string, InstalledAppEntry>(StringComparer.OrdinalIgnoreCase);

        // 1. Scan Start Menu shortcuts (.lnk) first so desktop apps get crisp real icons
        string[] startMenuDirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs)
        ];

        foreach (string dir in startMenuDirs)
        {
            ScanShortcutDirectory(dir, byName);
        }

        // 2. Scan shell:AppsFolder for Windows Store / UWP / MSIX apps (Calculator, Terminal, Camera, Teams, etc.)
        ScanShellAppsFolder(byName);

        return byName.Values
            .OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void ScanShortcutDirectory(string? rootDir, Dictionary<string, InstalledAppEntry> target)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
        {
            return;
        }

        var stack = new Stack<string>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            string current = stack.Pop();
            try
            {
                foreach (string file in Directory.EnumerateFiles(current, "*.lnk"))
                {
                    string displayName = Path.GetFileNameWithoutExtension(file).Trim();
                    if (ShouldIgnoreAppName(displayName))
                    {
                        continue;
                    }

                    if (!target.ContainsKey(displayName))
                    {
                        target[displayName] = new InstalledAppEntry(
                            DisplayName: displayName,
                            LaunchTarget: file,
                            IsAppUserModelId: false,
                            IconPath: file);
                    }
                }

                foreach (string subDir in Directory.EnumerateDirectories(current))
                {
                    stack.Push(subDir);
                }
            }
            catch
            {
                // Skip inaccessible folders silently
            }
        }
    }

    private static void ScanShellAppsFolder(Dictionary<string, InstalledAppEntry> target)
    {
        object? shellApp = null;
        object? appsFolder = null;
        object? items = null;

        try
        {
            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null)
            {
                return;
            }

            shellApp = Activator.CreateInstance(shellType);
            if (shellApp is null)
            {
                return;
            }

            dynamic dynShell = shellApp;
            appsFolder = dynShell.NameSpace("shell:AppsFolder");
            if (appsFolder is null)
            {
                return;
            }

            dynamic dynFolder = appsFolder;
            items = dynFolder.Items();
            if (items is null)
            {
                return;
            }

            dynamic dynItems = items;
            int count = (int)dynItems.Count;

            for (int i = 0; i < count; i++)
            {
                object? itemObj = null;
                try
                {
                    itemObj = dynItems.Item(i);
                    if (itemObj is null)
                    {
                        continue;
                    }

                    dynamic dynItem = itemObj;
                    string? name = dynItem.Name as string;
                    string? path = dynItem.Path as string;

                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path))
                    {
                        continue;
                    }

                    name = name.Trim();
                    path = path.Trim();

                    if (ShouldIgnoreAppName(name))
                    {
                        continue;
                    }

                    if (!target.ContainsKey(name))
                    {
                        bool isFilePath = File.Exists(path);
                        target[name] = new InstalledAppEntry(
                            DisplayName: name,
                            LaunchTarget: path,
                            IsAppUserModelId: !isFilePath,
                            IconPath: isFilePath ? path : $"shell:AppsFolder\\{path}");
                    }
                }
                catch
                {
                    // Skip malformed shell item
                }
                finally
                {
                    ReleaseCom(ref itemObj);
                }
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("Omnisearch.AppsFolder", ex);
        }
        finally
        {
            ReleaseCom(ref items);
            ReleaseCom(ref appsFolder);
            ReleaseCom(ref shellApp);
        }
    }

    private static bool ShouldIgnoreAppName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length < 2)
        {
            return true;
        }

        string lower = name.ToLowerInvariant();
        foreach (string token in IgnoredNameTokens)
        {
            if (lower.Contains(token, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static void ReleaseCom(ref object? comObject)
    {
        if (comObject is not null)
        {
            if (Marshal.IsComObject(comObject))
            {
                try { Marshal.ReleaseComObject(comObject); } catch { /* ignore */ }
            }

            comObject = null;
        }
    }
}
