using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using VisorTray.Core.Privacy;

namespace VisorTray.Services;

/// <summary>
/// Event-driven monitor for Windows microphone &amp; webcam activity using
/// HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore.
/// Uses kernel RegNotifyChangeKeyValue wait handles so idle CPU usage stays near 0%.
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

            RegistryKey? micKey = null;
            RegistryKey? camKey = null;

            try
            {
                while (!_disposed && !stopEvent.WaitOne(0))
                {
                    micKey ??= TryOpenReadOnlySubKey(MicrophoneConsentPath);
                    camKey ??= TryOpenReadOnlySubKey(WebcamConsentPath);

                    var waitHandles = new List<WaitHandle>(3) { stopEvent };
                    bool micArmed = ArmRegistryNotification(micKey, micChangedEvent);
                    if (micArmed)
                    {
                        waitHandles.Add(micChangedEvent);
                    }

                    bool camArmed = ArmRegistryNotification(camKey, camChangedEvent);
                    if (camArmed)
                    {
                        waitHandles.Add(camChangedEvent);
                    }

                    // If both keys are armed, sleep indefinitely until kernel notifies (0% CPU).
                    // If a key hasn't been created by Windows yet, wake every 15s to check.
                    int timeoutMs = (micArmed && camArmed) ? Timeout.Infinite : 15000;
                    int signaled = WaitHandle.WaitAny(waitHandles.ToArray(), timeoutMs);

                    if (signaled == 0 || _disposed)
                    {
                        break;
                    }

                    // Short debounce so multi-value ConsentStore writes coalesce cleanly
                    if (stopEvent.WaitOne(120))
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

    private static RegistryKey? TryOpenReadOnlySubKey(string path)
    {
        try
        {
            return Registry.CurrentUser.OpenSubKey(path, writable: false);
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
        var entries = new List<PrivacyConsentEntry>(8);
        CollectEntries(MicrophoneConsentPath, PrivacyDeviceKind.Microphone, entries);
        CollectEntries(WebcamConsentPath, PrivacyDeviceKind.Camera, entries);
        return PrivacyDeviceActivityEvaluator.Evaluate(entries);
    }

    private static void CollectEntries(
        string consentPath,
        PrivacyDeviceKind kind,
        List<PrivacyConsentEntry> target)
    {
        try
        {
            using RegistryKey? root = Registry.CurrentUser.OpenSubKey(consentPath, writable: false);
            if (root is null)
            {
                return;
            }

            foreach (string subKeyName in root.GetSubKeyNames())
            {
                if (string.Equals(subKeyName, "NonPackaged", StringComparison.OrdinalIgnoreCase))
                {
                    using RegistryKey? nonPackaged = root.OpenSubKey(subKeyName, writable: false);
                    if (nonPackaged is null)
                    {
                        continue;
                    }

                    foreach (string appKeyName in nonPackaged.GetSubKeyNames())
                    {
                        using RegistryKey? appKey = nonPackaged.OpenSubKey(appKeyName, writable: false);
                        if (appKey is not null && TryReadUsageTimes(appKey, out long start, out long stop))
                        {
                            target.Add(new PrivacyConsentEntry(kind, appKeyName, IsNonPackaged: true, start, stop));
                        }
                    }

                    continue;
                }

                using RegistryKey? packagedKey = root.OpenSubKey(subKeyName, writable: false);
                if (packagedKey is null)
                {
                    continue;
                }

                if (TryReadUsageTimes(packagedKey, out long pkgStart, out long pkgStop))
                {
                    target.Add(new PrivacyConsentEntry(kind, subKeyName, IsNonPackaged: false, pkgStart, pkgStop));
                }
                else
                {
                    // Some packaged entries nest instance subkeys beneath the package family key
                    foreach (string childName in packagedKey.GetSubKeyNames())
                    {
                        using RegistryKey? childKey = packagedKey.OpenSubKey(childName, writable: false);
                        if (childKey is not null && TryReadUsageTimes(childKey, out long childStart, out long childStop))
                        {
                            target.Add(new PrivacyConsentEntry(kind, subKeyName, IsNonPackaged: false, childStart, childStop));
                        }
                    }
                }
            }
        }
        catch
        {
            // Registry read failed or unavailable — return best-effort results silently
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
