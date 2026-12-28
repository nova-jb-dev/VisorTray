using System.Runtime.InteropServices;

namespace VisorTray.Native;

internal static class NativeMethods
{
    public const int GwlExStyle = -20;
    public const nint WsExToolWindow = 0x00000080;
    public const nint WsExTopMost = 0x00000008;
    public const nint WsExNoActivate = 0x08000000;

    public const uint WdaNone = 0x00000000;
    public const uint WdaExcludeFromCapture = 0x00000011;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr64(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr64(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);

    public static nint GetWindowLongPtr(nint hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);

    public static nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : SetWindowLong32(hWnd, nIndex, (int)dwNewLong);

    public static void ApplyVisorWindowStyles(nint hwnd, bool excludeFromCapture)
    {
        nint exStyle = GetWindowLongPtr(hwnd, GwlExStyle);
        exStyle |= WsExToolWindow | WsExTopMost | WsExNoActivate;
        SetWindowLongPtr(hwnd, GwlExStyle, exStyle);

        if (excludeFromCapture)
        {
            SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture);
        }
    }
}
