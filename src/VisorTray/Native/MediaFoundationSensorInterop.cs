using System.Runtime.InteropServices;
using System.Text;

namespace VisorTray.Native;

/// <summary>
/// Windows Media Foundation Sensor Activity Monitor COM bindings (mfidl.h / mfsensorgroup.dll).
/// Powers real-time, event-driven webcam streaming detection across all Win32 and UWP/MSIX apps.
/// </summary>
internal static class MediaFoundationSensorInterop
{
    // MF_VERSION = (MF_SDK_VERSION << 16) | MF_API_VERSION = (0x0002 << 16) | 0x0070
    public const uint MfVersion = 0x00020070;
    public const uint MfStartupLite = 0x00000001;

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFShutdown();

    [DllImport("mfsensorgroup.dll", ExactSpelling = true)]
    public static extern int MFCreateSensorActivityMonitor(
        IMFSensorActivitiesReportCallback pCallback,
        out IMFSensorActivityMonitor ppActivityMonitor);

    [ComImport]
    [Guid("39DC7F4A-B141-4719-813C-A7F46162A2B8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFSensorProcessActivity
    {
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int GetStreamingState([MarshalAs(UnmanagedType.Bool)] out bool streamingState);
        [PreserveSig] int GetStreamingMode(out int streamingMode);
        [PreserveSig] int GetReportTime(out long fileTime);
    }

    [ComImport]
    [Guid("3E8C4BE1-A8C2-4528-90DE-2851BDE5FEAD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFSensorActivityReport
    {
        [PreserveSig] int GetFriendlyName([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder friendlyName, uint cchFriendlyName, out uint pcchWritten);
        [PreserveSig] int GetSymbolicLink([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder symbolicLink, uint cchSymbolicLink, out uint pcchWritten);
        [PreserveSig] int GetProcessCount(out uint pcCount);
        [PreserveSig] int GetProcessActivity(uint index, out IMFSensorProcessActivity processActivity);
    }

    [ComImport]
    [Guid("683F7A5E-4A19-43CD-B1A9-DBF4AB3F7777")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFSensorActivitiesReport
    {
        [PreserveSig] int GetCount(out uint pcCount);
        [PreserveSig] int GetActivityReport(uint index, out IMFSensorActivityReport sensorActivityReport);
        [PreserveSig] int GetActivityReportByDeviceName([MarshalAs(UnmanagedType.LPWStr)] string symbolicName, out IMFSensorActivityReport sensorActivityReport);
    }

    [ComImport]
    [Guid("DE5072EE-DBE3-46DC-8A87-B6F631194751")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFSensorActivitiesReportCallback
    {
        [PreserveSig] int OnActivitiesReport(IMFSensorActivitiesReport sensorActivitiesReport);
    }

    [ComImport]
    [Guid("D0CEF145-B3F4-4340-A2E5-7A5080CA05CB")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFSensorActivityMonitor
    {
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
    }
}
