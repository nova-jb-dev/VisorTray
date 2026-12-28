using System.Runtime.InteropServices;
using System.Windows.Threading;
using VisorTray.Core.Hud;
using VisorTray.Core.Media;
using VisorTray.Native;

namespace VisorTray.Services;

internal sealed class VolumeChangedEventArgs(VolumeHudSnapshot snapshot, bool isFromExpandedSlider) : EventArgs
{
    public VolumeHudSnapshot Snapshot { get; } = snapshot;
    public bool IsFromExpandedSlider { get; } = isFromExpandedSlider;
}

/// <summary>
/// Manages Windows Core Audio (WASAPI) default render endpoint metering, event-driven
/// IAudioEndpointVolumeCallback notifications, master volume/mute, active output device
/// enumeration, and default output device switching.
///
/// All COM interface calls are strictly confined to the owning WPF UI Dispatcher thread,
/// and IMMNotificationClient / IAudioEndpointVolumeCallback handlers NEVER invoke COM APIs
/// or acquire locks synchronously inside Core Audio callback threads (preventing MMDevApi
/// re-entrancy and STA/MTA deadlocks).
/// </summary>
internal sealed class CoreAudioService :
    CoreAudioInterop.IMMNotificationClient,
    CoreAudioInterop.IAudioEndpointVolumeCallback,
    IDisposable
{
    private static readonly Guid ExpandedSliderEventContext = new("5C013D5A-91C4-4E53-A1C1-77647D27A101");
    private static readonly Guid PillScrollEventContext = new("5C013D5A-91C4-4E53-A1C1-77647D27A102");

    private readonly Dispatcher _dispatcher;
    private CoreAudioInterop.IMMDeviceEnumerator? _enumerator;
    private CoreAudioInterop.IMMDevice? _defaultDevice;
    private CoreAudioInterop.IAudioMeterInformation? _meterInfo;
    private CoreAudioInterop.IAudioEndpointVolume? _endpointVolume;
    private bool _volumeCallbackRegistered;
    private int _rebindScheduled;
    private int _needsEndpointRebind;
    private volatile bool _disposed;

    public event EventHandler? AudioDevicesChanged;
    public event EventHandler<VolumeChangedEventArgs>? VolumeChanged;

    public CoreAudioService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;

        try
        {
            Type? enumeratorType = Type.GetTypeFromCLSID(CoreAudioInterop.ClsidMMDeviceEnumerator);
            if (enumeratorType is not null &&
                Activator.CreateInstance(enumeratorType) is CoreAudioInterop.IMMDeviceEnumerator enumerator)
            {
                _enumerator = enumerator;
                _enumerator.RegisterEndpointNotificationCallback(this);
                BindDefaultEndpoint();
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("CoreAudio.Init", ex);
        }
    }

    public float GetPeakLevel()
    {
        if (_disposed || _meterInfo is null)
        {
            return 0f;
        }

        try
        {
            if (_meterInfo.GetPeakValue(out float peak) == 0)
            {
                return Math.Clamp(peak, 0f, 1f);
            }
        }
        catch
        {
            // Device may have been invalidated during a switch; ignore until rebind
        }

        return 0f;
    }

    public VolumeHudSnapshot GetMasterVolume()
    {
        if (_disposed || _endpointVolume is null)
        {
            return new VolumeHudSnapshot(0.5f, false);
        }

        try
        {
            float level = 0.5f;
            bool muted = false;
            _endpointVolume.GetMasterVolumeLevelScalar(out level);
            _endpointVolume.GetMute(out muted);
            return new VolumeHudSnapshot(Math.Clamp(level, 0f, 1f), muted);
        }
        catch
        {
            return new VolumeHudSnapshot(0.5f, false);
        }
    }

    public void SetMasterVolume(float scalar, bool fromExpandedSlider = true)
    {
        if (_disposed || _endpointVolume is null)
        {
            return;
        }

        try
        {
            Guid context = fromExpandedSlider ? ExpandedSliderEventContext : PillScrollEventContext;
            _endpointVolume.SetMasterVolumeLevelScalar(Math.Clamp(scalar, 0f, 1f), ref context);
        }
        catch
        {
            // Ignore transient COM errors
        }
    }

    public VolumeHudSnapshot AdjustMasterVolumeByWheel(int wheelDelta)
    {
        if (_disposed || _endpointVolume is null)
        {
            return new VolumeHudSnapshot(0.5f, false);
        }

        try
        {
            float current = 0.5f;
            bool muted = false;
            _endpointVolume.GetMasterVolumeLevelScalar(out current);
            _endpointVolume.GetMute(out muted);

            var (nextLevel, nextMuted) = VolumeStepCalculator.ApplyScrollDelta(current, muted, wheelDelta);

            Guid context = PillScrollEventContext;
            if (nextMuted != muted)
            {
                _endpointVolume.SetMute(nextMuted, ref context);
            }

            _endpointVolume.SetMasterVolumeLevelScalar(nextLevel, ref context);
            return new VolumeHudSnapshot(nextLevel, nextMuted);
        }
        catch
        {
            return GetMasterVolume();
        }
    }

    public void ToggleMute(bool fromExpandedSlider = true)
    {
        if (_disposed || _endpointVolume is null)
        {
            return;
        }

        try
        {
            if (_endpointVolume.GetMute(out bool muted) == 0)
            {
                Guid context = fromExpandedSlider ? ExpandedSliderEventContext : PillScrollEventContext;
                _endpointVolume.SetMute(!muted, ref context);
            }
        }
        catch
        {
            // Ignore transient COM errors
        }
    }

    public IReadOnlyList<AudioOutputDeviceInfo> GetOutputDevices()
    {
        var result = new List<AudioOutputDeviceInfo>();
        if (_disposed || _enumerator is null)
        {
            return result;
        }

        string? defaultId = null;
        if (_defaultDevice is not null)
        {
            try { _defaultDevice.GetId(out defaultId); } catch { /* ignore */ }
        }

        CoreAudioInterop.IMMDeviceCollection? collection = null;
        try
        {
            if (_enumerator.EnumAudioEndpoints(
                    CoreAudioInterop.EDataFlow.Render,
                    CoreAudioInterop.DeviceStateActive,
                    out collection) != 0 || collection is null)
            {
                return result;
            }

            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                CoreAudioInterop.IMMDevice? device = null;
                try
                {
                    if (collection.Item(i, out device) != 0 || device is null)
                    {
                        continue;
                    }

                    device.GetId(out string id);
                    string friendlyName = GetDeviceFriendlyName(device) ?? "Audio Output";
                    bool isDefault = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                    result.Add(new AudioOutputDeviceInfo(id, friendlyName, isDefault));
                }
                finally
                {
                    ReleaseCom(ref device);
                }
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("CoreAudio.Enum", ex);
        }
        finally
        {
            ReleaseCom(ref collection);
        }

        return result;
    }

    public IReadOnlyList<AudioInputDeviceInfo> GetInputDevices()
    {
        var result = new List<AudioInputDeviceInfo>();
        if (_disposed || _enumerator is null)
        {
            return result;
        }

        string? defaultId = GetDefaultEndpointId(CoreAudioInterop.EDataFlow.Capture);

        CoreAudioInterop.IMMDeviceCollection? collection = null;
        try
        {
            if (_enumerator.EnumAudioEndpoints(
                    CoreAudioInterop.EDataFlow.Capture,
                    CoreAudioInterop.DeviceStateActive,
                    out collection) != 0 || collection is null)
            {
                return result;
            }

            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                CoreAudioInterop.IMMDevice? device = null;
                try
                {
                    if (collection.Item(i, out device) != 0 || device is null)
                    {
                        continue;
                    }

                    device.GetId(out string id);
                    string friendlyName = GetDeviceFriendlyName(device) ?? "Microphone";
                    bool isDefault = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                    result.Add(new AudioInputDeviceInfo(id, friendlyName, isDefault));
                }
                finally
                {
                    ReleaseCom(ref device);
                }
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("CoreAudio.EnumCapture", ex);
        }
        finally
        {
            ReleaseCom(ref collection);
        }

        return result;
    }

    public bool SetDefaultOutputDevice(string deviceId) =>
        SetDefaultEndpointInternal(deviceId, rebindRenderEndpoint: true);

    public bool SetDefaultInputDevice(string deviceId) =>
        SetDefaultEndpointInternal(deviceId, rebindRenderEndpoint: false);

    private bool SetDefaultEndpointInternal(string deviceId, bool rebindRenderEndpoint)
    {
        if (_disposed || string.IsNullOrWhiteSpace(deviceId))
        {
            return false;
        }

        object? policyObj = null;
        try
        {
            Type? policyType = Type.GetTypeFromCLSID(CoreAudioInterop.ClsidPolicyConfigClient);
            if (policyType is null)
            {
                return false;
            }

            policyObj = Activator.CreateInstance(policyType);
            if (policyObj is CoreAudioInterop.IPolicyConfig policyConfig)
            {
                policyConfig.SetDefaultEndpoint(deviceId, CoreAudioInterop.ERole.Console);
                policyConfig.SetDefaultEndpoint(deviceId, CoreAudioInterop.ERole.Multimedia);
                policyConfig.SetDefaultEndpoint(deviceId, CoreAudioInterop.ERole.Communications);
            }
            else if (policyObj is CoreAudioInterop.IPolicyConfigVista policyVista)
            {
                policyVista.SetDefaultEndpoint(deviceId, CoreAudioInterop.ERole.Console);
                policyVista.SetDefaultEndpoint(deviceId, CoreAudioInterop.ERole.Multimedia);
                policyVista.SetDefaultEndpoint(deviceId, CoreAudioInterop.ERole.Communications);
            }
            else
            {
                return false;
            }

            if (rebindRenderEndpoint)
            {
                RebindDefaultEndpoint();
            }

            AudioDevicesChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            CrashLogger.Log(rebindRenderEndpoint ? "CoreAudio.SetDefault" : "CoreAudio.SetDefaultInput", ex);
            return false;
        }
        finally
        {
            if (policyObj is not null && Marshal.IsComObject(policyObj))
            {
                Marshal.ReleaseComObject(policyObj);
            }
        }
    }

    private string? GetDefaultEndpointId(CoreAudioInterop.EDataFlow flow)
    {
        if (_enumerator is null)
        {
            return null;
        }

        CoreAudioInterop.IMMDevice? device = null;
        try
        {
            if (_enumerator.GetDefaultAudioEndpoint(flow, CoreAudioInterop.ERole.Multimedia, out device) != 0 ||
                device is null)
            {
                ReleaseCom(ref device);
                if (_enumerator.GetDefaultAudioEndpoint(flow, CoreAudioInterop.ERole.Communications, out device) != 0 ||
                    device is null)
                {
                    return null;
                }
            }

            return device.GetId(out string id) == 0 ? id : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            ReleaseCom(ref device);
        }
    }

    private void ScheduleAsyncRebind(bool rebindEndpoint)
    {
        if (_disposed)
        {
            return;
        }

        if (rebindEndpoint)
        {
            Interlocked.Exchange(ref _needsEndpointRebind, 1);
        }

        if (Interlocked.Exchange(ref _rebindScheduled, 1) != 0)
        {
            return;
        }

        // Dispatch asynchronously back to the STA UI thread so the Core Audio callback thread
        // returns immediately without ever blocking or re-entering MMDevApi.
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Interlocked.Exchange(ref _rebindScheduled, 0);
            if (_disposed)
            {
                return;
            }

            if (Interlocked.Exchange(ref _needsEndpointRebind, 0) != 0)
            {
                RebindDefaultEndpoint();
            }

            AudioDevicesChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void RebindDefaultEndpoint()
    {
        if (_disposed)
        {
            return;
        }

        ReleaseDefaultEndpointObjects();
        BindDefaultEndpoint();
    }

    private void BindDefaultEndpoint()
    {
        if (_enumerator is null)
        {
            return;
        }

        try
        {
            if (_enumerator.GetDefaultAudioEndpoint(
                    CoreAudioInterop.EDataFlow.Render,
                    CoreAudioInterop.ERole.Multimedia,
                    out var device) != 0 || device is null)
            {
                return;
            }

            _defaultDevice = device;

            Guid meterIid = CoreAudioInterop.IidIAudioMeterInformation;
            if (_defaultDevice.Activate(ref meterIid, CoreAudioInterop.ClsCtxAll, nint.Zero, out object meterObj) == 0)
            {
                _meterInfo = meterObj as CoreAudioInterop.IAudioMeterInformation;
            }

            Guid volIid = CoreAudioInterop.IidIAudioEndpointVolume;
            if (_defaultDevice.Activate(ref volIid, CoreAudioInterop.ClsCtxAll, nint.Zero, out object volObj) == 0)
            {
                _endpointVolume = volObj as CoreAudioInterop.IAudioEndpointVolume;
                if (_endpointVolume is not null && _endpointVolume.RegisterControlChangeNotify(this) == 0)
                {
                    _volumeCallbackRegistered = true;
                }
            }
        }
        catch (Exception ex)
        {
            CrashLogger.Log("CoreAudio.Bind", ex);
        }
    }

    private static string? GetDeviceFriendlyName(CoreAudioInterop.IMMDevice device)
    {
        CoreAudioInterop.IPropertyStore? store = null;
        try
        {
            if (device.OpenPropertyStore(CoreAudioInterop.StgmRead, out store) != 0 || store is null)
            {
                return null;
            }

            var key = CoreAudioInterop.PkeyDeviceFriendlyName;
            if (store.GetValue(ref key, out var pv) == 0)
            {
                try
                {
                    return pv.GetStringValue();
                }
                finally
                {
                    CoreAudioInterop.PropVariantClear(ref pv);
                }
            }
        }
        catch
        {
            // Ignore property read errors
        }
        finally
        {
            ReleaseCom(ref store);
        }

        return null;
    }

    private void ReleaseDefaultEndpointObjects()
    {
        if (_endpointVolume is not null && _volumeCallbackRegistered)
        {
            try { _endpointVolume.UnregisterControlChangeNotify(this); } catch { /* ignore */ }
            _volumeCallbackRegistered = false;
        }

        ReleaseCom(ref _meterInfo);
        ReleaseCom(ref _endpointVolume);
        ReleaseCom(ref _defaultDevice);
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

    // IAudioEndpointVolumeCallback (fired on Windows Core Audio MTA thread: zero COM calls, zero locks!)
    public int OnNotify(nint pNotifyData)
    {
        if (_disposed || pNotifyData == nint.Zero)
        {
            return 0;
        }

        try
        {
            var data = Marshal.PtrToStructure<CoreAudioInterop.AudioVolumeNotificationData>(pNotifyData);
            var snapshot = new VolumeHudSnapshot(Math.Clamp(data.fMasterVolume, 0f, 1f), data.bMuted);
            bool fromExpandedSlider = data.guidEventContext == ExpandedSliderEventContext;
            var args = new VolumeChangedEventArgs(snapshot, fromExpandedSlider);
            _dispatcher.BeginInvoke(() =>
            {
                if (!_disposed)
                {
                    VolumeChanged?.Invoke(this, args);
                }
            });
        }
        catch
        {
            // Never throw across COM callback boundary
        }

        return 0;
    }

    // IMMNotificationClient callbacks (called on MTA audio notification thread: zero COM calls, zero locks!)
    public void OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState)
    {
        ScheduleAsyncRebind(rebindEndpoint: true);
    }

    public void OnDeviceAdded(string pwstrDeviceId)
    {
        ScheduleAsyncRebind(rebindEndpoint: false);
    }

    public void OnDeviceRemoved(string pwstrDeviceId)
    {
        ScheduleAsyncRebind(rebindEndpoint: true);
    }

    public void OnDefaultDeviceChanged(CoreAudioInterop.EDataFlow flow, CoreAudioInterop.ERole role, string? pwstrDefaultDeviceId)
    {
        if (flow == CoreAudioInterop.EDataFlow.Render &&
            role is CoreAudioInterop.ERole.Multimedia or CoreAudioInterop.ERole.Console)
        {
            ScheduleAsyncRebind(rebindEndpoint: true);
        }
        else if (flow == CoreAudioInterop.EDataFlow.Capture &&
                 role is CoreAudioInterop.ERole.Multimedia or CoreAudioInterop.ERole.Console or CoreAudioInterop.ERole.Communications)
        {
            ScheduleAsyncRebind(rebindEndpoint: false);
        }
    }

    public void OnPropertyValueChanged(string pwstrDeviceId, CoreAudioInterop.PropertyKey key)
    {
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_enumerator is not null)
        {
            try { _enumerator.UnregisterEndpointNotificationCallback(this); } catch { /* ignore */ }
        }

        ReleaseDefaultEndpointObjects();
        ReleaseCom(ref _enumerator);
    }
}
