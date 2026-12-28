using System.Runtime.InteropServices;
using System.Windows.Threading;
using VisorTray.Native;

namespace VisorTray.Services;

/// <summary>
/// Installs lightweight low-level mouse & keyboard hooks ONLY while the visor is pinned expanded,
/// enabling click-outside and Esc dismissal without ever stealing focus from the user's active app.
/// Immediately unhooks when collapsed so idle overhead is zero.
/// </summary>
internal sealed class DismissInputHookService : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Func<NativeMethods.RECT> _getPillScreenRectPx;
    private readonly Action _onDismissRequested;

    // Keep delegates rooted as instance fields so GC never collects them while hooked
    private readonly NativeMethods.LowLevelHookProc _mouseProc;
    private readonly NativeMethods.LowLevelHookProc _keyboardProc;

    private nint _mouseHook;
    private nint _keyboardHook;
    private bool _isArmed;

    public DismissInputHookService(
        Dispatcher dispatcher,
        Func<NativeMethods.RECT> getPillScreenRectPx,
        Action onDismissRequested)
    {
        _dispatcher = dispatcher;
        _getPillScreenRectPx = getPillScreenRectPx;
        _onDismissRequested = onDismissRequested;
        _mouseProc = MouseHookCallback;
        _keyboardProc = KeyboardHookCallback;
    }

    public void SetArmed(bool armed)
    {
        if (_isArmed == armed)
        {
            return;
        }

        _isArmed = armed;
        if (armed)
        {
            InstallHooks();
        }
        else
        {
            UninstallHooks();
        }
    }

    private void InstallHooks()
    {
        nint module = NativeMethods.GetModuleHandleW(null);
        if (_mouseHook == 0)
        {
            _mouseHook = NativeMethods.SetWindowsHookExW(NativeMethods.WhMouseLl, _mouseProc, module, 0);
        }

        if (_keyboardHook == 0)
        {
            _keyboardHook = NativeMethods.SetWindowsHookExW(NativeMethods.WhKeyboardLl, _keyboardProc, module, 0);
        }
    }

    private void UninstallHooks()
    {
        if (_mouseHook != 0)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = 0;
        }

        if (_keyboardHook != 0)
        {
            NativeMethods.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = 0;
        }
    }

    private nint MouseHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && _isArmed)
        {
            int msg = wParam.ToInt32();
            if (msg is NativeMethods.WmLButtonDown or NativeMethods.WmRButtonDown or NativeMethods.WmMButtonDown)
            {
                var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                NativeMethods.RECT pillRect = _getPillScreenRectPx();
                if (!pillRect.Contains(info.pt.X, info.pt.Y))
                {
                    _dispatcher.BeginInvoke(_onDismissRequested);
                }
            }
        }

        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private nint KeyboardHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && _isArmed)
        {
            int msg = wParam.ToInt32();
            if (msg is NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown)
            {
                var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                if (info.vkCode == NativeMethods.VkEscape)
                {
                    _dispatcher.BeginInvoke(_onDismissRequested);
                    return (nint)1; // Consume Escape cleanly while collapsing the visor
                }
            }
        }

        return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        _isArmed = false;
        UninstallHooks();
    }
}
