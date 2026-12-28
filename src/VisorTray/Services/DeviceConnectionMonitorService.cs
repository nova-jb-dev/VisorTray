using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;
using VisorTray.Core.Hud;
using VisorTray.Core.Media;

namespace VisorTray.Services;

/// <summary>
/// Event-driven detector for newly connected audio devices (via Core Audio endpoint arrivals)
/// and USB/HID/webcam peripherals (via Win32 WM_DEVICECHANGE + SetupAPI friendly names).
/// Coalesces multi-interface hardware arrivals (~450ms) into a single clean heads-up notification.
/// </summary>
internal sealed class DeviceConnectionMonitorService : IDisposable
{
    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int DbtDevTypDeviceInterface = 5;
    private const uint DeviceNotifyWindowHandle = 0x00000000;
    private const uint DeviceNotifyAllInterfaceClasses = 0x00000004;

    private const uint SpdrpDeviceDesc = 0x00000000;
    private const uint SpdrpFriendlyName = 0x0000000C;

    private static readonly Guid GuidDevInterfaceUsbDevice = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");
    private static readonly Guid GuidDevInterfaceKeyboard = new("884B96C3-56EF-11D1-BC8C-00A0C91405DD");
    private static readonly Guid GuidDevInterfaceMouse = new("378DE44C-56EF-11D1-BC8C-00A0C91405DD");
    private static readonly Guid GuidDevInterfaceDisk = new("53F56307-B6BF-11D0-94F2-00A0C91EFB8B");
    private static readonly Guid GuidDevInterfaceCamera = new("E5323777-F976-4F5B-9B55-B94699C46E44");
    private static readonly Guid GuidDevInterfaceHid = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    private readonly DispatcherTimer _coalesceTimer;
    private readonly DeviceArrivalCoalescer _coalescer = new();
    private readonly Dictionary<string, (string Name, bool IsCapture)> _knownAudioEndpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string FriendlyName, ConnectedDeviceCategory? Hint, Guid ClassGuid)> _knownInterfaceDevices = new(StringComparer.OrdinalIgnoreCase);

    private HwndSource? _hwndSource;
    private nint _deviceNotifyHandle;
    private bool _audioBaselineCaptured;
    private bool _enabled = true;
    private bool _disposed;

    public event EventHandler<DeviceConnectedNotification>? DeviceConnected;

    public DeviceConnectionMonitorService()
    {
        _coalesceTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _coalesceTimer.Tick += (_, _) =>
        {
            _coalesceTimer.Stop();
            if (_disposed || !_enabled)
            {
                return;
            }

            DeviceConnectedNotification? best = _coalescer.FlushBest(DateTimeOffset.UtcNow);
            if (best is not null)
            {
                DeviceConnected?.Invoke(this, best);
            }
        };
    }

    public void Attach(HwndSource hwndSource, bool enabled)
    {
        _enabled = enabled;
        _hwndSource = hwndSource;
        _hwndSource.AddHook(WndProc);

        try
        {
            var filter = new DEV_BROADCAST_DEVICEINTERFACE_FILTER
            {
                dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE_FILTER>(),
                dbcc_devicetype = DbtDevTypDeviceInterface,
                dbcc_reserved = 0,
                dbcc_classguid = Guid.Empty
            };

            _deviceNotifyHandle = RegisterDeviceNotificationW(
                hwndSource.Handle,
                ref filter,
                DeviceNotifyWindowHandle | DeviceNotifyAllInterfaceClasses);
        }
        catch (Exception ex)
        {
            CrashLogger.Log("DeviceMonitor.Register", ex);
        }
    }

    public void Configure(bool enabled)
    {
        _enabled = enabled;
        if (!enabled)
        {
            _coalesceTimer.Stop();
            _coalescer.Reset();
        }
    }

    /// <summary>
    /// Called on the UI Dispatcher whenever CoreAudioService refreshes active output/input endpoints.
    /// Captures the initial baseline silently on startup, then reports newly connected and disconnected endpoints.
    /// </summary>
    public void ObserveAudioEndpoints(
        IReadOnlyList<AudioOutputDeviceInfo> outputs,
        IReadOnlyList<AudioInputDeviceInfo> inputs)
    {
        if (_disposed)
        {
            return;
        }

        var currentMap = new Dictionary<string, (string Name, bool IsCapture)>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in outputs) currentMap[o.Id] = (o.Name, false);
        foreach (var i in inputs) currentMap[i.Id] = (i.Name, true);

        if (!_audioBaselineCaptured)
        {
            _knownAudioEndpoints.Clear();
            foreach (var kv in currentMap) _knownAudioEndpoints[kv.Key] = kv.Value;
            _audioBaselineCaptured = true;
            return;
        }

        if (_enabled)
        {
            // Newly connected endpoints
            foreach (var output in outputs)
            {
                if (!_knownAudioEndpoints.ContainsKey(output.Id))
                {
                    OfferCandidate(output.Name, hint: null, isAudioEndpoint: true, isConnected: true);
                }
            }

            foreach (var input in inputs)
            {
                if (!_knownAudioEndpoints.ContainsKey(input.Id))
                {
                    OfferCandidate(input.Name, hint: ConnectedDeviceCategory.Microphone, isAudioEndpoint: true, isConnected: true);
                }
            }

            // Disconnected endpoints
            foreach (var kv in _knownAudioEndpoints)
            {
                if (!currentMap.ContainsKey(kv.Key))
                {
                    OfferCandidate(
                        kv.Value.Name,
                        hint: kv.Value.IsCapture ? ConnectedDeviceCategory.Microphone : null,
                        isAudioEndpoint: true,
                        isConnected: false);
                }
            }
        }

        _knownAudioEndpoints.Clear();
        foreach (var kv in currentMap) _knownAudioEndpoints[kv.Key] = kv.Value;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (_disposed || !_enabled || msg != WmDeviceChange || lParam == nint.Zero)
        {
            return nint.Zero;
        }

        int evt = wParam.ToInt32();
        if (evt != DbtDeviceArrival && evt != DbtDeviceRemoveComplete)
        {
            return nint.Zero;
        }

        bool isConnected = evt == DbtDeviceArrival;

        try
        {
            var header = Marshal.PtrToStructure<DEV_BROADCAST_HDR>(lParam);
            if (header.dbch_devicetype != DbtDevTypDeviceInterface)
            {
                return nint.Zero;
            }

            int classGuidOffset = Marshal.SizeOf<DEV_BROADCAST_HDR>();
            Guid classGuid = Marshal.PtrToStructure<Guid>(lParam + classGuidOffset);
            int nameOffset = classGuidOffset + Marshal.SizeOf<Guid>();
            string? interfacePath = Marshal.PtrToStringUni(lParam + nameOffset);

            if (string.IsNullOrWhiteSpace(interfacePath))
            {
                return nint.Zero;
            }

            // Filter to user-meaningful peripheral interface classes so internal OS pseudo-devices stay silent
            ConnectedDeviceCategory? hint = MapInterfaceClassToHint(classGuid);
            if (hint is null)
            {
                return nint.Zero;
            }

            string? friendlyName = TryResolveDeviceFriendlyName(interfacePath);
            if (isConnected)
            {
                if (!string.IsNullOrWhiteSpace(friendlyName))
                {
                    _knownInterfaceDevices[interfacePath] = (friendlyName, hint, classGuid);
                }
            }
            else if (string.IsNullOrWhiteSpace(friendlyName) &&
                     _knownInterfaceDevices.TryGetValue(interfacePath, out var cached))
            {
                friendlyName = cached.FriendlyName;
                hint = cached.Hint;
                classGuid = cached.ClassGuid;
                _knownInterfaceDevices.Remove(interfacePath);
            }
            else
            {
                _knownInterfaceDevices.Remove(interfacePath);
            }

            if (!string.IsNullOrWhiteSpace(friendlyName))
            {
                // For generic HID arrivals/removals, only accept recognized named peripherals (e.g. controllers)
                if (classGuid == GuidDevInterfaceHid)
                {
                    var classified = DeviceConnectionClassifier.Classify(
                        friendlyName,
                        hintCategory: null,
                        isAudioEndpoint: false,
                        isConnected: isConnected);
                    if (classified is not null && classified.Category != ConnectedDeviceCategory.UsbDevice)
                    {
                        OfferClassified(classified);
                    }
                }
                else
                {
                    OfferCandidate(friendlyName, hint, isAudioEndpoint: false, isConnected: isConnected);
                }
            }
        }
        catch
        {
            // Never disrupt WndProc on malformed device arrival/removal broadcasts
        }

        return nint.Zero;
    }

    private static ConnectedDeviceCategory? MapInterfaceClassToHint(Guid classGuid)
    {
        if (classGuid == GuidDevInterfaceKeyboard) return ConnectedDeviceCategory.Keyboard;
        if (classGuid == GuidDevInterfaceMouse) return ConnectedDeviceCategory.Mouse;
        if (classGuid == GuidDevInterfaceCamera) return ConnectedDeviceCategory.Camera;
        if (classGuid == GuidDevInterfaceDisk) return ConnectedDeviceCategory.UsbDevice;
        if (classGuid == GuidDevInterfaceUsbDevice) return ConnectedDeviceCategory.UsbDevice;
        if (classGuid == GuidDevInterfaceHid) return ConnectedDeviceCategory.UsbDevice;
        return null;
    }

    private void OfferCandidate(string rawName, ConnectedDeviceCategory? hint, bool isAudioEndpoint, bool isConnected)
    {
        DeviceConnectedNotification? notification = DeviceConnectionClassifier.Classify(rawName, hint, isAudioEndpoint, isConnected);
        if (notification is not null)
        {
            OfferClassified(notification);
        }
    }

    private void OfferClassified(DeviceConnectedNotification notification)
    {
        if (_coalescer.Offer(notification, DateTimeOffset.UtcNow))
        {
            _coalesceTimer.Stop();
            _coalesceTimer.Start();
        }
    }

    private static string? TryResolveDeviceFriendlyName(string deviceInterfacePath)
    {
        nint devInfoSet = SetupDiCreateDeviceInfoList(nint.Zero, nint.Zero);
        if (devInfoSet == nint.Zero || devInfoSet == new nint(-1))
        {
            return null;
        }

        try
        {
            var interfaceData = new SP_DEVICE_INTERFACE_DATA
            {
                cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
            };

            if (!SetupDiOpenDeviceInterfaceW(devInfoSet, deviceInterfacePath, 0, ref interfaceData))
            {
                return null;
            }

            var devInfoData = new SP_DEVINFO_DATA
            {
                cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>()
            };

            // Pass a minimal detail buffer just to populate SP_DEVINFO_DATA (returns false with ERROR_INSUFFICIENT_BUFFER, which still fills devInfoData!)
            int detailHeaderSize = IntPtr.Size == 8 ? 8 : 6;
            nint detailBuf = Marshal.AllocHGlobal(detailHeaderSize + 16);
            try
            {
                Marshal.WriteInt32(detailBuf, detailHeaderSize);
                SetupDiGetDeviceInterfaceDetailW(
                    devInfoSet,
                    ref interfaceData,
                    detailBuf,
                    (uint)(detailHeaderSize + 16),
                    out _,
                    ref devInfoData);
            }
            finally
            {
                Marshal.FreeHGlobal(detailBuf);
            }

            if (devInfoData.DevInst == 0)
            {
                return null;
            }

            string? friendly = TryGetRegistryPropertyString(devInfoSet, ref devInfoData, SpdrpFriendlyName);
            if (!string.IsNullOrWhiteSpace(friendly))
            {
                return friendly;
            }

            return TryGetRegistryPropertyString(devInfoSet, ref devInfoData, SpdrpDeviceDesc);
        }
        catch
        {
            return null;
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfoSet);
        }
    }

    private static string? TryGetRegistryPropertyString(nint devInfoSet, ref SP_DEVINFO_DATA devInfoData, uint property)
    {
        byte[] buffer = new byte[512];
        if (!SetupDiGetDeviceRegistryPropertyW(
                devInfoSet,
                ref devInfoData,
                property,
                out _,
                buffer,
                (uint)buffer.Length,
                out uint requiredSize) || requiredSize <= 2)
        {
            return null;
        }

        int byteCount = (int)Math.Min(requiredSize, (uint)buffer.Length);
        string text = Encoding.Unicode.GetString(buffer, 0, byteCount).TrimEnd('\0').Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _coalesceTimer.Stop();

        if (_deviceNotifyHandle != nint.Zero)
        {
            try { UnregisterDeviceNotification(_deviceNotifyHandle); } catch { /* ignore */ }
            _deviceNotifyHandle = nint.Zero;
        }

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEV_BROADCAST_HDR
    {
        public int dbch_size;
        public int dbch_devicetype;
        public int dbch_reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEV_BROADCAST_DEVICEINTERFACE_FILTER
    {
        public int dbcc_size;
        public int dbcc_devicetype;
        public int dbcc_reserved;
        public Guid dbcc_classguid;
        public char dbcc_name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public nuint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public nuint Reserved;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint RegisterDeviceNotificationW(
        nint hRecipient,
        ref DEV_BROADCAST_DEVICEINTERFACE_FILTER notificationFilter,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterDeviceNotification(nint handle);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern nint SetupDiCreateDeviceInfoList(nint classGuid, nint hwndParent);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiOpenDeviceInterfaceW(
        nint deviceInfoSet,
        string devicePath,
        uint openFlags,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        nint deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        nint deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(
        nint deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        uint property,
        out uint propertyRegDataType,
        byte[] propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(nint deviceInfoSet);
}
