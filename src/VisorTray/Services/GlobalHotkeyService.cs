using System.Windows.Interop;
using VisorTray.Core.Input;
using VisorTray.Native;

namespace VisorTray.Services;

internal sealed class GlobalHotkeyService : IDisposable
{
    public const int ToggleVisorHotkeyId = 0x5654; // "VT"
    public const int ClipboardHotkeyId = 0x5643;   // "VC"
    public const int OmnisearchHotkeyId = 0x564B;  // "VK"

    private readonly Dictionary<int, Action> _handlers = new();
    private HwndSource? _hwndSource;
    private nint _hwnd;

    public void Attach(HwndSource hwndSource)
    {
        Detach();
        _hwndSource = hwndSource;
        _hwnd = hwndSource.Handle;
        _hwndSource.AddHook(WndProc);
    }

    public bool Register(int id, string? shortcut, Action handler)
    {
        if (_hwnd == 0)
        {
            return false;
        }

        Unregister(id);

        if (!HotkeyParser.TryParse(shortcut, out HotkeyChord chord))
        {
            return false;
        }

        bool ok = NativeMethods.RegisterHotKey(_hwnd, id, (uint)chord.Modifiers, chord.VirtualKeyCode);
        if (ok)
        {
            _handlers[id] = handler;
        }

        return ok;
    }

    public void Unregister(int id)
    {
        if (_hwnd != 0 && _handlers.Remove(id))
        {
            NativeMethods.UnregisterHotKey(_hwnd, id);
        }
    }

    public void UnregisterAll()
    {
        if (_hwnd != 0)
        {
            foreach (int id in _handlers.Keys.ToArray())
            {
                NativeMethods.UnregisterHotKey(_hwnd, id);
            }
        }

        _handlers.Clear();
    }

    public void Detach()
    {
        UnregisterAll();

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        _hwnd = 0;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WmHotkey)
        {
            int id = wParam.ToInt32();
            if (_handlers.TryGetValue(id, out Action? handler))
            {
                handled = true;
                handler();
            }
        }

        return nint.Zero;
    }

    public void Dispose() => Detach();
}
