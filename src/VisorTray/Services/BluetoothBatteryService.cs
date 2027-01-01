using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using VisorTray.Core.Bluetooth;

namespace VisorTray.Services;

/// <summary>
/// Lightweight native Windows PnP Bluetooth battery reader using cfgmgr32.dll
/// (CM_Get_DevNode_PropertyW with DEVPKEY_Bluetooth_Battery).
/// Runs lazily on demand, on device connect/disconnect, and on a gentle 10-minute
/// check for low-battery peeks — maintaining ~0% idle CPU.
/// </summary>
internal sealed class BluetoothBatteryService : IDisposable
{
    private const uint CrSuccess = 0x00000000;
    private const uint CrBufferSmall = 0x0000001A;
    private const uint CmGetIdListFilterEnumerator = 0x00000001;
    private const uint CmGetIdListFilterPresent = 0x00000100;
    private const uint CmLocateDevNodeNormal = 0x00000000;
    private const uint DnStarted = 0x00000008;

    private const uint DevPropTypeByte = 0x00000003;
    private const uint DevPropTypeString = 0x00000012;

    private static readonly DEVPROPKEY DevPkeyBluetoothBattery = new()
    {
        fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"),
        pid = 2
    };

    private static readonly DEVPROPKEY DevPkeyDeviceFriendlyName = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 14
    };

    private static readonly DEVPROPKEY DevPkeyDeviceDesc = new()
    {
        fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        pid = 2
    };

    private static readonly string[] BluetoothEnumerators = ["BTHENUM", "BTHLE", "BTHLEDEVICE"];

    private static readonly string[] GenericChildNameTokens =
    [
        "hands-free",
        "battery service",
        "generic attribute",
        "bluetooth le",
        "hid device",
        "avrcp",
        "service"
    ];

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _initialDelayTimer;
    private readonly DispatcherTimer _debouncedRefreshTimer;
    private readonly DispatcherTimer _periodicCheckTimer;
    private readonly BluetoothBatteryEvaluator _evaluator = new();
    private readonly object _gate = new();

    private IReadOnlyList<BluetoothDeviceBattery> _latestReadings = Array.Empty<BluetoothDeviceBattery>();
    private DateTimeOffset _lastScanUtc = DateTimeOffset.MinValue;
    private int _scanInFlight;
    private bool _enabled;
    private bool _lowBatteryPeekEnabled;
    private bool _disposed;

    public IReadOnlyList<BluetoothDeviceBattery> LatestReadings
    {
        get
        {
            lock (_gate)
            {
                return _latestReadings;
            }
        }
    }

    public event EventHandler<IReadOnlyList<BluetoothDeviceBattery>>? ReadingsUpdated;
    public event EventHandler<LowBatteryPeekAlert>? LowBatteryDetected;

    public BluetoothBatteryService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;

        _initialDelayTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(3.5)
        };
        _initialDelayTimer.Tick += (_, _) =>
        {
            _initialDelayTimer.Stop();
            TriggerRefreshAsync(emitLowBatteryPeeks: true);
        };

        _debouncedRefreshTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1600)
        };
        _debouncedRefreshTimer.Tick += (_, _) =>
        {
            _debouncedRefreshTimer.Stop();
            TriggerRefreshAsync(emitLowBatteryPeeks: true);
        };

        // Very gentle background cadence only when low-battery peek is active
        _periodicCheckTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMinutes(10)
        };
        _periodicCheckTimer.Tick += (_, _) => TriggerRefreshAsync(emitLowBatteryPeeks: true);
    }

    public void Configure(bool enableBatteryBadges, bool enableLowBatteryPeek)
    {
        if (_disposed)
        {
            return;
        }

        bool wasEnabled = _enabled;
        _enabled = enableBatteryBadges;
        _lowBatteryPeekEnabled = enableBatteryBadges && enableLowBatteryPeek;

        if (!_enabled)
        {
            _initialDelayTimer.Stop();
            _debouncedRefreshTimer.Stop();
            _periodicCheckTimer.Stop();
            _evaluator.Reset();

            lock (_gate)
            {
                _latestReadings = Array.Empty<BluetoothDeviceBattery>();
            }

            ReadingsUpdated?.Invoke(this, Array.Empty<BluetoothDeviceBattery>());
            return;
        }

        if (_lowBatteryPeekEnabled)
        {
            if (!_periodicCheckTimer.IsEnabled)
            {
                _periodicCheckTimer.Start();
            }
        }
        else
        {
            _periodicCheckTimer.Stop();
        }

        if (!wasEnabled && !_initialDelayTimer.IsEnabled)
        {
            _initialDelayTimer.Start();
        }
    }

    public void NotifyDeviceTopologyChanged()
    {
        if (_disposed || !_enabled)
        {
            return;
        }

        _debouncedRefreshTimer.Stop();
        _debouncedRefreshTimer.Start();
    }

    public void RequestRefreshIfStale(TimeSpan? minInterval = null)
    {
        if (_disposed || !_enabled)
        {
            return;
        }

        TimeSpan threshold = minInterval ?? TimeSpan.FromSeconds(15);
        if ((DateTimeOffset.UtcNow - _lastScanUtc) < threshold)
        {
            return;
        }

        TriggerRefreshAsync(emitLowBatteryPeeks: true);
    }

    private void TriggerRefreshAsync(bool emitLowBatteryPeeks)
    {
        if (_disposed || !_enabled)
        {
            return;
        }

        if (Interlocked.Exchange(ref _scanInFlight, 1) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                IReadOnlyList<BluetoothDeviceBattery> snapshot = QueryPresentBluetoothBatteries();
                _lastScanUtc = DateTimeOffset.UtcNow;

                lock (_gate)
                {
                    _latestReadings = snapshot;
                }

                IReadOnlyList<LowBatteryPeekAlert> lowAlerts = emitLowBatteryPeeks && _lowBatteryPeekEnabled
                    ? _evaluator.ObserveSnapshot(snapshot)
                    : Array.Empty<LowBatteryPeekAlert>();

                if (!_disposed)
                {
                    _dispatcher.BeginInvoke(() =>
                    {
                        if (_disposed || !_enabled)
                        {
                            return;
                        }

                        ReadingsUpdated?.Invoke(this, snapshot);
                        foreach (LowBatteryPeekAlert alert in lowAlerts)
                        {
                            LowBatteryDetected?.Invoke(this, alert);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                CrashLogger.Log("BluetoothBattery.Query", ex);
            }
            finally
            {
                Interlocked.Exchange(ref _scanInFlight, 0);
            }
        });
    }

    private static IReadOnlyList<BluetoothDeviceBattery> QueryPresentBluetoothBatteries()
    {
        var byNormalizedName = new Dictionary<string, BluetoothDeviceBattery>(StringComparer.OrdinalIgnoreCase);

        foreach (string enumerator in BluetoothEnumerators)
        {
            foreach (string instanceId in EnumeratePresentDeviceIds(enumerator))
            {
                if (CM_Locate_DevNodeW(out uint devInst, instanceId, CmLocateDevNodeNormal) != CrSuccess)
                {
                    continue;
                }

                if (!TryReadByteProperty(devInst, DevPkeyBluetoothBattery, out byte batteryPercent) ||
                    batteryPercent > 100)
                {
                    continue;
                }

                // Skip non-started or errored phantom devnodes
                if (CM_Get_DevNode_Status(out uint status, out uint problem, devInst, 0) == CrSuccess &&
                    ((status & DnStarted) == 0 || problem != 0))
                {
                    continue;
                }

                string deviceName = ResolveHumanFriendlyDeviceName(devInst, instanceId);
                string key = BluetoothBatteryEvaluator.NormalizeDeviceName(deviceName);
                if (string.IsNullOrEmpty(key))
                {
                    key = instanceId;
                }

                var entry = new BluetoothDeviceBattery(
                    DeviceInstanceId: instanceId,
                    DeviceName: deviceName,
                    BatteryPercent: batteryPercent,
                    IsConnected: true);

                // Prefer non-zero battery readings when duplicate GATT/HFP nodes exist for the same device
                if (!byNormalizedName.TryGetValue(key, out BluetoothDeviceBattery? existing) ||
                    (existing.BatteryPercent == 0 && entry.BatteryPercent > 0))
                {
                    byNormalizedName[key] = entry;
                }
            }
        }

        return byNormalizedName.Values
            .OrderBy(r => r.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string ResolveHumanFriendlyDeviceName(uint devInst, string fallbackInstanceId)
    {
        string? ownFriendly = TryReadStringProperty(devInst, DevPkeyDeviceFriendlyName);
        string? ownDesc = TryReadStringProperty(devInst, DevPkeyDeviceDesc);
        string candidate = !string.IsNullOrWhiteSpace(ownFriendly) ? ownFriendly.Trim() : (ownDesc?.Trim() ?? string.Empty);

        // Many Bluetooth HFP/BLE child service nodes have generic names like "Hands-Free AG" or "Battery Service".
        // Walk up one parent devnode to fetch the real paired device name (e.g. "WH-1000XM5", "MX Master 3S").
        if (string.IsNullOrWhiteSpace(candidate) || LooksLikeGenericChildNodeName(candidate))
        {
            if (CM_Get_Parent(out uint parentInst, devInst, 0) == CrSuccess)
            {
                string? parentFriendly = TryReadStringProperty(parentInst, DevPkeyDeviceFriendlyName);
                if (!string.IsNullOrWhiteSpace(parentFriendly) && !LooksLikeGenericChildNodeName(parentFriendly))
                {
                    return parentFriendly.Trim();
                }

                string? parentDesc = TryReadStringProperty(parentInst, DevPkeyDeviceDesc);
                if (!string.IsNullOrWhiteSpace(parentDesc) && !LooksLikeGenericChildNodeName(parentDesc))
                {
                    return parentDesc.Trim();
                }
            }
        }

        return string.IsNullOrWhiteSpace(candidate) ? fallbackInstanceId : candidate;
    }

    private static bool LooksLikeGenericChildNodeName(string name)
    {
        string lower = name.Trim().ToLowerInvariant();
        if (lower.Length < 3)
        {
            return true;
        }

        foreach (string token in GenericChildNameTokens)
        {
            if (lower.Equals(token, StringComparison.Ordinal) ||
                lower.StartsWith(token + " ", StringComparison.Ordinal) ||
                lower.Contains("battery service", StringComparison.Ordinal) ||
                lower.Contains("generic attribute", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<string> EnumeratePresentDeviceIds(string enumerator)
    {
        uint flags = CmGetIdListFilterEnumerator | CmGetIdListFilterPresent;
        if (CM_Get_Device_ID_List_SizeW(out uint charLen, enumerator, flags) != CrSuccess || charLen <= 1)
        {
            return Array.Empty<string>();
        }

        char[] buffer = new char[charLen];
        if (CM_Get_Device_ID_ListW(enumerator, buffer, charLen, flags) != CrSuccess)
        {
            return Array.Empty<string>();
        }

        var ids = new List<string>();
        int start = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] == '\0')
            {
                if (i > start)
                {
                    ids.Add(new string(buffer, start, i - start));
                }
                else
                {
                    break; // double-null terminator
                }

                start = i + 1;
            }
        }

        return ids;
    }

    private static bool TryReadByteProperty(uint devInst, DEVPROPKEY key, out byte value)
    {
        value = 0;
        byte[] buf = new byte[4];
        uint size = (uint)buf.Length;

        uint cr = CM_Get_DevNode_PropertyW(devInst, in key, out uint propType, buf, ref size, 0);
        if (cr == CrSuccess && propType == DevPropTypeByte && size >= 1)
        {
            value = buf[0];
            return true;
        }

        return false;
    }

    private static string? TryReadStringProperty(uint devInst, DEVPROPKEY key)
    {
        uint size = 0;
        uint cr = CM_Get_DevNode_PropertyW(devInst, in key, out uint propType, null, ref size, 0);
        if (cr != CrBufferSmall || size < 2 || size > 4096)
        {
            return null;
        }

        byte[] buf = new byte[size];
        cr = CM_Get_DevNode_PropertyW(devInst, in key, out propType, buf, ref size, 0);
        if (cr != CrSuccess || propType != DevPropTypeString || size < 2)
        {
            return null;
        }

        return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _initialDelayTimer.Stop();
        _debouncedRefreshTimer.Stop();
        _periodicCheckTimer.Stop();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(
        out uint pulLen,
        [MarshalAs(UnmanagedType.LPWStr)] string? pszFilter,
        uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(
        [MarshalAs(UnmanagedType.LPWStr)] string? pszFilter,
        [Out] char[] buffer,
        uint bufferLen,
        uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(
        out uint pdnDevInst,
        [MarshalAs(UnmanagedType.LPWStr)] string pDeviceID,
        uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(
        out uint pdnDevInst,
        uint dnDevInst,
        uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_DevNode_Status(
        out uint pulStatus,
        out uint pulProblemNumber,
        uint dnDevInst,
        uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        in DEVPROPKEY propertyKey,
        out uint propertyType,
        [Out] byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);
}
