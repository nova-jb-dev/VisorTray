using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using VisorTray.Core.Privacy;

namespace VisorTray.Services;

/// <summary>
/// Monitors Windows microphone &amp; webcam activity using CapabilityAccessManager\ConsentStore
/// across both HKCU and HKLM (64-bit registry view). Uses kernel RegNotifyChangeKeyValue wait
/// handles for instant wakeup plus a lightweight 1.5s fallback so updates are never missed.
/// </summary>
internal sealed class PrivacyDeviceMonitorService : IDisposable
{
    private const string MicrophoneConsentPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    private const string WebcamConsentPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";

    private const uint RegNotifyChangeName = 0x00000001;
    private const uint RegNotifyChangeLastSet = 0x00000004;
    private const uint RegNotifyFilter = RegNotifyChangeName | RegNotifyChangeLastSet;
    private const int FallbackPollIntervalMs = 1500;

    private readonly Dispatcher _dispatcher;
    private readonly object _lifecycleLock = new();

    private ManualResetEvent? _stopEvent;
    private Thread? _watcherThread;
    private bool _enabled;
    private volatile bool _disposed;

    public PrivacyActivitySnapshot Current { get; private set; } = PrivacyActivitySnapshot.Empty;
    public event EventHandler<PrivacyActivitySnapshot>? ActivityChanged;

    public PrivacyDeviceMonitorService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public void Configure(bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        lock (_lifecycleLock)
        {
            if (_enabled == enabled)
            {
                return;
            }

            _enabled = enabled;
            if (enabled)
            {
                StartWatcherLocked();
            }
            else
            {
                StopWatcherLocked();
                PublishSnapshot(PrivacyActivitySnapshot.Empty);
            }
        }
    }

    private void StartWatcherLocked()
    {
        StopWatcherLocked();

        _stopEvent = new ManualResetEvent(false);
        var stopSignal = _stopEvent;

        _watcherThread = new Thread(() => WatcherLoop(stopSignal))
        {
            Name = "VisorTray.PrivacyDeviceWatcher",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal
        };
        _watcherThread.Start();
    }

    private void StopWatcherLocked()
    {
        if (_stopEvent is not null)
        {
            try { _stopEvent.Set(); } catch { /* ignore */ }
        }

        if (_watcherThread is not null && _watcherThread.IsAlive)
        {
            try { _watcherThread.Join(TimeSpan.FromMilliseconds(350)); } catch { /* ignore */ }
        }

        _watcherThread = null;

        if (_stopEvent is not null)
        {
            try { _stopEvent.Dispose(); } catch { /* ignore */ }
            _stopEvent = null;
        }
    }

    private void WatcherLoop(ManualResetEvent stopEvent)
    {
        try
        {
            // Initial snapshot immediately on start
            PublishSnapshot(ReadCurrentSnapshot());

            using var micChangedEvent = new AutoResetEvent(false);
            using var camChangedEvent = new AutoResetEvent(false);
            using RegistryKey hkcuBase = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);

            RegistryKey? micKey = null;
            RegistryKey? camKey = null;

            try
            {
                while (!_disposed && !stopEvent.WaitOne(0))
                {
                    micKey ??= TryOpenReadOnlySubKey(hkcuBase, MicrophoneConsentPath);
                    camKey ??= TryOpenReadOnlySubKey(hkcuBase, WebcamConsentPath);

                    var waitHandles = new List<WaitHandle>(3) { stopEvent };
                    if (ArmRegistryNotification(micKey, micChangedEvent))
                    {
                        waitHandles.Add(micChangedEvent);
                    }

                    if (ArmRegistryNotification(camKey, camChangedEvent))
                    {
                        waitHandles.Add(camChangedEvent);
                    }

                    // Instant wakeup when HKCU ConsentStore fires, plus 1.5s lightweight safety check
                    // covering HKLM / newly created subkeys without missing transitions.
                    int signaled = WaitHandle.WaitAny(waitHandles.ToArray(), FallbackPollIntervalMs);

                    if (signaled == 0 || _disposed)
                    {
                        break;
                    }

                    // Coalesce rapid multi-value ConsentStore writes when woken by registry notify
                    if (signaled != WaitHandle.WaitTimeout && stopEvent.WaitOne(100))
                    {
                        break;
                    }

                    PublishSnapshot(ReadCurrentSnapshot());
                }
            }
            finally
            {
                micKey?.Dispose();
                camKey?.Dispose();
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("PrivacyMonitor.Loop", ex);
        }
    }

    private static RegistryKey? TryOpenReadOnlySubKey(RegistryKey root, string path)
    {
        try
        {
            return root.OpenSubKey(path, writable: false);
        }
        catch
        {
            return null;
        }
    }

    private static bool ArmRegistryNotification(RegistryKey? key, AutoResetEvent signalEvent)
    {
        if (key is null)
        {
            return false;
        }

        try
        {
            int hr = RegNotifyChangeKeyValue(
                key.Handle,
                bWatchSubtree: true,
                RegNotifyFilter,
                signalEvent.SafeWaitHandle,
                fAsynchronous: true);
            return hr == 0;
        }
        catch
        {
            return false;
        }
    }

    private static PrivacyActivitySnapshot ReadCurrentSnapshot()
    {
        var entries = new List<PrivacyConsentEntry>(12);

        CollectHiveEntries(RegistryHive.CurrentUser, MicrophoneConsentPath, PrivacyDeviceKind.Microphone, entries);
        CollectHiveEntries(RegistryHive.CurrentUser, WebcamConsentPath, PrivacyDeviceKind.Camera, entries);
        CollectHiveEntries(RegistryHive.LocalMachine, MicrophoneConsentPath, PrivacyDeviceKind.Microphone, entries);
        CollectHiveEntries(RegistryHive.LocalMachine, WebcamConsentPath, PrivacyDeviceKind.Camera, entries);

        return PrivacyDeviceActivityEvaluator.Evaluate(entries);
    }

    private static void CollectHiveEntries(
        RegistryHive hive,
        string consentPath,
        PrivacyDeviceKind kind,
        List<PrivacyConsentEntry> target)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using RegistryKey? root = TryOpenReadOnlySubKey(baseKey, consentPath);
            if (root is null)
            {
                return;
            }

            string[] subKeyNames = TryGetSubKeyNames(root);
            foreach (string subKeyName in subKeyNames)
            {
                if (string.Equals(subKeyName, "NonPackaged", StringComparison.OrdinalIgnoreCase))
                {
                    using RegistryKey? nonPackaged = TryOpenReadOnlySubKey(root, subKeyName);
                    if (nonPackaged is null)
                    {
                        continue;
                    }

                    foreach (string appKeyName in TryGetSubKeyNames(nonPackaged))
                    {
                        using RegistryKey? appKey = TryOpenReadOnlySubKey(nonPackaged, appKeyName);
                        if (appKey is not null && TryReadUsageTimes(appKey, out long start, out long stop))
                        {
                            target.Add(new PrivacyConsentEntry(kind, appKeyName, IsNonPackaged: true, start, stop));
                        }
                    }

                    continue;
                }

                using RegistryKey? packagedKey = TryOpenReadOnlySubKey(root, subKeyName);
                if (packagedKey is null)
                {
                    continue;
                }

                if (TryReadUsageTimes(packagedKey, out long pkgStart, out long pkgStop))
                {
                    target.Add(new PrivacyConsentEntry(kind, subKeyName, IsNonPackaged: false, pkgStart, pkgStop));
                }

                // Always inspect direct child subkeys too (some Windows 11 packaged apps nest active instances)
                foreach (string childName in TryGetSubKeyNames(packagedKey))
                {
                    using RegistryKey? childKey = TryOpenReadOnlySubKey(packagedKey, childName);
                    if (childKey is not null && TryReadUsageTimes(childKey, out long childStart, out long childStop))
                    {
                        target.Add(new PrivacyConsentEntry(kind, subKeyName, IsNonPackaged: false, childStart, childStop));
                    }
                }
            }
        }
        catch
        {
            // Hive unavailable or access denied — return best-effort results silently
        }
    }

    private static string[] TryGetSubKeyNames(RegistryKey key)
    {
        try
        {
            return key.GetSubKeyNames();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static bool TryReadUsageTimes(RegistryKey key, out long start, out long stop)
    {
        start = ReadQword(key, "LastUsedTimeStart");
        if (start <= 0)
        {
            stop = 0;
            return false;
        }

        stop = ReadQword(key, "LastUsedTimeStop");
        return true;
    }

    private static long ReadQword(RegistryKey key, string valueName)
    {
        try
        {
            object? raw = key.GetValue(valueName);
            return raw switch
            {
                long l => l,
                ulong ul => unchecked((long)ul),
                int i => i,
                uint ui => ui,
                byte[] bytes when bytes.Length >= 8 => BitConverter.ToInt64(bytes, 0),
                _ => 0L
            };
        }
        catch
        {
            return 0L;
        }
    }

    private void PublishSnapshot(PrivacyActivitySnapshot next)
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_disposed)
            {
                return;
            }

            if (Current.StructurallyEquals(next))
            {
                return;
            }

            Current = next;
            ActivityChanged?.Invoke(this, next);
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_lifecycleLock)
        {
            _enabled = false;
            StopWatcherLocked();
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegNotifyChangeKeyValue(
        SafeRegistryHandle hKey,
        [MarshalAs(UnmanagedType.Bool)] bool bWatchSubtree,
        uint dwNotifyFilter,
        SafeWaitHandle hEvent,
        [MarshalAs(UnmanagedType.Bool)] bool fAsynchronous);
}
