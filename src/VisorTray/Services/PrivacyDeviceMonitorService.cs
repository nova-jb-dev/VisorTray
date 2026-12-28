using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using VisorTray.Core.Privacy;
using VisorTray.Native;

namespace VisorTray.Services;

/// <summary>
/// Monitors active Windows microphone &amp; webcam usage across all Win32 and UWP/MSIX apps using:
/// 1. Core Audio WASAPI active capture sessions (IAudioSessionManager2 on EDataFlow.Capture) for microphones.
/// 2. Media Foundation Sensor Activity Monitor (IMFSensorActivityMonitor) for real-time webcam streaming.
/// 3. CapabilityAccessManager\ConsentStore registry (HKCU + HKLM) as a complementary fallback.
///
/// Runs on a dedicated MTA background thread with its own isolated COM objects so the WPF UI
/// Dispatcher and CoreAudioService are never blocked or re-entered.
/// </summary>
internal sealed class PrivacyDeviceMonitorService :
    MediaFoundationSensorInterop.IMFSensorActivitiesReportCallback,
    IDisposable
{
    private const string MicrophoneConsentPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";

    private const string WebcamConsentPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";

    private const uint RegNotifyChangeName = 0x00000001;
    private const uint RegNotifyChangeLastSet = 0x00000004;
    private const uint RegNotifyFilter = RegNotifyChangeName | RegNotifyChangeLastSet;
    private const int AudioCaptureScanIntervalMs = 750;

    private readonly Dispatcher _dispatcher;
    private readonly object _lifecycleLock = new();
    private readonly object _cameraReportLock = new();
    private readonly int _ownProcessId = Environment.ProcessId;

    private List<PrivacyConsentEntry> _mfActiveCameraEntries = new();
    private ManualResetEvent? _stopEvent;
    private AutoResetEvent? _cameraChangedEvent;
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
        _cameraChangedEvent = new AutoResetEvent(false);
        var stopSignal = _stopEvent;
        var camSignal = _cameraChangedEvent;

        _watcherThread = new Thread(() => WatcherLoop(stopSignal, camSignal))
        {
            Name = "VisorTray.PrivacyDeviceWatcher",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal
        };
        _watcherThread.SetApartmentState(ApartmentState.MTA);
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
            try { _watcherThread.Join(TimeSpan.FromMilliseconds(500)); } catch { /* ignore */ }
        }

        _watcherThread = null;

        if (_stopEvent is not null)
        {
            try { _stopEvent.Dispose(); } catch { /* ignore */ }
            _stopEvent = null;
        }

        if (_cameraChangedEvent is not null)
        {
            try { _cameraChangedEvent.Dispose(); } catch { /* ignore */ }
            _cameraChangedEvent = null;
        }

        lock (_cameraReportLock)
        {
            _mfActiveCameraEntries.Clear();
        }
    }

    private void WatcherLoop(ManualResetEvent stopEvent, AutoResetEvent cameraChangedEvent)
    {
        bool mfStarted = false;
        MediaFoundationSensorInterop.IMFSensorActivityMonitor? sensorMonitor = null;
        CoreAudioInterop.IMMDeviceEnumerator? audioEnumerator = null;

        using var micRegEvent = new AutoResetEvent(false);
        using var camRegEvent = new AutoResetEvent(false);
        using RegistryKey hkcuBase = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);

        RegistryKey? micKey = null;
        RegistryKey? camKey = null;

        try
        {
            // 1. Start Media Foundation Sensor Activity Monitor (event-driven webcam detection)
            try
            {
                if (MediaFoundationSensorInterop.MFStartup(
                        MediaFoundationSensorInterop.MfVersion,
                        MediaFoundationSensorInterop.MfStartupLite) == 0)
                {
                    mfStarted = true;
                    if (MediaFoundationSensorInterop.MFCreateSensorActivityMonitor(this, out var monitor) == 0 &&
                        monitor is not null)
                    {
                        sensorMonitor = monitor;
                        sensorMonitor.Start();
                    }
                }
            }
            catch (Exception ex)
            {
                CrashLogger.Log("PrivacyMonitor.MFInit", ex);
            }

            // 2. Create isolated MTA Core Audio enumerator for active microphone capture sessions
            try
            {
                Type? enumeratorType = Type.GetTypeFromCLSID(CoreAudioInterop.ClsidMMDeviceEnumerator);
                if (enumeratorType is not null)
                {
                    audioEnumerator = Activator.CreateInstance(enumeratorType) as CoreAudioInterop.IMMDeviceEnumerator;
                }
            }
            catch (Exception ex)
            {
                CrashLogger.Log("PrivacyMonitor.AudioInit", ex);
            }

            // Initial snapshot immediately on startup
            PublishSnapshot(CollectAllSignals(audioEnumerator));

            while (!_disposed && !stopEvent.WaitOne(0))
            {
                micKey ??= TryOpenReadOnlySubKey(hkcuBase, MicrophoneConsentPath);
                camKey ??= TryOpenReadOnlySubKey(hkcuBase, WebcamConsentPath);

                var waitHandles = new List<WaitHandle>(4) { stopEvent, cameraChangedEvent };
                if (ArmRegistryNotification(micKey, micRegEvent))
                {
                    waitHandles.Add(micRegEvent);
                }

                if (ArmRegistryNotification(camKey, camRegEvent))
                {
                    waitHandles.Add(camRegEvent);
                }

                // Instant wakeup on Media Foundation camera event or ConsentStore registry change,
                // plus 750ms Core Audio capture-session scan for real-time microphone tracking.
                int signaled = WaitHandle.WaitAny(waitHandles.ToArray(), AudioCaptureScanIntervalMs);

                if (signaled == 0 || _disposed)
                {
                    break;
                }

                if (signaled >= 2 && stopEvent.WaitOne(80))
                {
                    break;
                }

                PublishSnapshot(CollectAllSignals(audioEnumerator));
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("PrivacyMonitor.Loop", ex);
        }
        finally
        {
            micKey?.Dispose();
            camKey?.Dispose();

            if (sensorMonitor is not null)
            {
                try { sensorMonitor.Stop(); } catch { /* ignore */ }
                ReleaseCom(ref sensorMonitor);
            }

            if (mfStarted)
            {
                try { MediaFoundationSensorInterop.MFShutdown(); } catch { /* ignore */ }
            }

            ReleaseCom(ref audioEnumerator);
        }
    }

    // -------------------------------------------------------------------------
    // Source 1: Media Foundation IMFSensorActivitiesReportCallback (Webcam)
    // -------------------------------------------------------------------------

    public int OnActivitiesReport(MediaFoundationSensorInterop.IMFSensorActivitiesReport sensorActivitiesReport)
    {
        if (_disposed || sensorActivitiesReport is null)
        {
            return 0;
        }

        var activeEntries = new List<PrivacyConsentEntry>();
        try
        {
            if (sensorActivitiesReport.GetCount(out uint reportCount) == 0)
            {
                long nowFileTime = DateTime.UtcNow.ToFileTimeUtc();

                for (uint i = 0; i < reportCount; i++)
                {
                    MediaFoundationSensorInterop.IMFSensorActivityReport? report = null;
                    try
                    {
                        if (sensorActivitiesReport.GetActivityReport(i, out report) != 0 || report is null)
                        {
                            continue;
                        }

                        if (report.GetProcessCount(out uint processCount) != 0 || processCount == 0)
                        {
                            continue;
                        }

                        for (uint p = 0; p < processCount; p++)
                        {
                            MediaFoundationSensorInterop.IMFSensorProcessActivity? procActivity = null;
                            try
                            {
                                if (report.GetProcessActivity(p, out procActivity) != 0 || procActivity is null)
                                {
                                    continue;
                                }

                                if (procActivity.GetStreamingState(out bool isStreaming) != 0 || !isStreaming)
                                {
                                    continue;
                                }

                                uint pid = 0;
                                procActivity.GetProcessId(out pid);
                                if (pid == _ownProcessId)
                                {
                                    continue;
                                }

                                long reportTime = nowFileTime;
                                if (procActivity.GetReportTime(out long ft) == 0 && ft > 0)
                                {
                                    reportTime = ft;
                                }

                                string appKey = ResolveProcessName(pid) ?? "Camera";
                                activeEntries.Add(new PrivacyConsentEntry(
                                    PrivacyDeviceKind.Camera,
                                    appKey,
                                    IsNonPackaged: true,
                                    LastUsedTimeStart: reportTime,
                                    LastUsedTimeStop: 0));
                            }
                            finally
                            {
                                ReleaseCom(ref procActivity);
                            }
                        }
                    }
                    finally
                    {
                        ReleaseCom(ref report);
                    }
                }
            }
        }
        catch
        {
            // Never throw across COM callback boundary
        }

        lock (_cameraReportLock)
        {
            _mfActiveCameraEntries = activeEntries;
        }

        try { _cameraChangedEvent?.Set(); } catch { /* ignore */ }
        return 0;
    }

    // -------------------------------------------------------------------------
    // Source 2: Core Audio WASAPI Active Capture Sessions (Microphone)
    // -------------------------------------------------------------------------

    private void CollectActiveCaptureAudioSessions(
        CoreAudioInterop.IMMDeviceEnumerator? enumerator,
        List<PrivacyConsentEntry> target)
    {
        if (enumerator is null)
        {
            return;
        }

        CoreAudioInterop.IMMDeviceCollection? collection = null;
        try
        {
            if (enumerator.EnumAudioEndpoints(
                    CoreAudioInterop.EDataFlow.Capture,
                    CoreAudioInterop.DeviceStateActive,
                    out collection) != 0 || collection is null)
            {
                return;
            }

            collection.GetCount(out uint deviceCount);
            long nowFileTime = DateTime.UtcNow.ToFileTimeUtc();

            for (uint d = 0; d < deviceCount; d++)
            {
                CoreAudioInterop.IMMDevice? device = null;
                CoreAudioInterop.IAudioSessionManager2? sessionManager = null;
                CoreAudioInterop.IAudioSessionEnumerator? sessionEnum = null;
                try
                {
                    if (collection.Item(d, out device) != 0 || device is null)
                    {
                        continue;
                    }

                    Guid iid = CoreAudioInterop.IidIAudioSessionManager2;
                    if (device.Activate(ref iid, CoreAudioInterop.ClsCtxAll, nint.Zero, out object mgrObj) != 0 ||
                        mgrObj is not CoreAudioInterop.IAudioSessionManager2 mgr)
                    {
                        continue;
                    }

                    sessionManager = mgr;
                    if (sessionManager.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum is null)
                    {
                        continue;
                    }

                    if (sessionEnum.GetCount(out int sessionCount) != 0 || sessionCount <= 0)
                    {
                        continue;
                    }

                    for (int s = 0; s < sessionCount; s++)
                    {
                        CoreAudioInterop.IAudioSessionControl? control = null;
                        try
                        {
                            if (sessionEnum.GetSession(s, out control) != 0 || control is null)
                            {
                                continue;
                            }

                            if (control.GetState(out CoreAudioInterop.AudioSessionState state) != 0 ||
                                state != CoreAudioInterop.AudioSessionState.Active)
                            {
                                continue;
                            }

                            uint pid = 0;
                            string? appKey = null;

                            if (control is CoreAudioInterop.IAudioSessionControl2 control2)
                            {
                                // S_OK (0) means system sounds session; S_FALSE (1) means normal app
                                if (control2.IsSystemSoundsSession() == 0)
                                {
                                    continue;
                                }

                                if (control2.GetProcessId(out pid) == 0 && pid == _ownProcessId)
                                {
                                    continue;
                                }

                                appKey = ResolveProcessName(pid);
                                if (string.IsNullOrWhiteSpace(appKey) &&
                                    control2.GetSessionIdentifier(out string sid) == 0)
                                {
                                    appKey = ExtractExeFromSessionIdentifier(sid);
                                }
                            }

                            if (string.IsNullOrWhiteSpace(appKey) &&
                                control.GetDisplayName(out string displayName) == 0 &&
                                !string.IsNullOrWhiteSpace(displayName) &&
                                !displayName.StartsWith("@", StringComparison.Ordinal))
                            {
                                appKey = displayName;
                            }

                            target.Add(new PrivacyConsentEntry(
                                PrivacyDeviceKind.Microphone,
                                appKey ?? "Microphone",
                                IsNonPackaged: true,
                                LastUsedTimeStart: nowFileTime,
                                LastUsedTimeStop: 0));
                        }
                        finally
                        {
                            ReleaseCom(ref control);
                        }
                    }
                }
                catch
                {
                    // Ignore transient COM errors during device hotplug
                }
                finally
                {
                    ReleaseCom(ref sessionEnum);
                    ReleaseCom(ref sessionManager);
                    ReleaseCom(ref device);
                }
            }
        }
        catch
        {
            // Ignore transient enumeration errors
        }
        finally
        {
            ReleaseCom(ref collection);
        }
    }

    // -------------------------------------------------------------------------
    // Source 3: CapabilityAccessManager\ConsentStore Registry Fallback
    // -------------------------------------------------------------------------

    private PrivacyActivitySnapshot CollectAllSignals(CoreAudioInterop.IMMDeviceEnumerator? audioEnumerator)
    {
        var entries = new List<PrivacyConsentEntry>(12);

        // 1. Live Media Foundation camera streaming reports
        lock (_cameraReportLock)
        {
            if (_mfActiveCameraEntries.Count > 0)
            {
                entries.AddRange(_mfActiveCameraEntries);
            }
        }

        // 2. Live Core Audio capture sessions (microphone)
        CollectActiveCaptureAudioSessions(audioEnumerator, entries);

        // 3. CapabilityAccessManager ConsentStore registry fallback (HKCU + HKLM)
        CollectHiveEntries(RegistryHive.CurrentUser, MicrophoneConsentPath, PrivacyDeviceKind.Microphone, entries);
        CollectHiveEntries(RegistryHive.CurrentUser, WebcamConsentPath, PrivacyDeviceKind.Camera, entries);
        CollectHiveEntries(RegistryHive.LocalMachine, MicrophoneConsentPath, PrivacyDeviceKind.Microphone, entries);
        CollectHiveEntries(RegistryHive.LocalMachine, WebcamConsentPath, PrivacyDeviceKind.Camera, entries);

        return PrivacyDeviceActivityEvaluator.Evaluate(entries);
    }

    private static string? ResolveProcessName(uint pid)
    {
        if (pid == 0)
        {
            return null;
        }

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return string.IsNullOrWhiteSpace(proc.ProcessName) ? null : proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractExeFromSessionIdentifier(string? sessionIdentifier)
    {
        if (string.IsNullOrWhiteSpace(sessionIdentifier))
        {
            return null;
        }

        // Session IDs look like "{0.0.1.00000000}.{guid}|\Device\HarddiskVolume3\...\Discord.exe%b{...}"
        int exeIdx = sessionIdentifier.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx <= 0)
        {
            return null;
        }

        string beforeExe = sessionIdentifier[..exeIdx];
        int lastSep = beforeExe.LastIndexOfAny(['\\', '/', '|']);
        return lastSep >= 0 && lastSep + 1 < beforeExe.Length
            ? beforeExe[(lastSep + 1)..]
            : beforeExe;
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

            foreach (string subKeyName in TryGetSubKeyNames(root))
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
            // Hive unavailable or access denied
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

    private static void ReleaseCom<T>(ref T? comObject) where T : class
    {
        if (comObject is not null)
        {
            if (Marshal.IsComObject(comObject))
            {
                Marshal.ReleaseComObject(comObject);
            }

            comObject = null;
        }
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
