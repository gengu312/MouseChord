using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MouseChord.Win.Native;

public sealed class InputHooks : IDisposable
{
    private IntPtr _kbdHook;
    private IntPtr _mouseHook;
    private readonly Win32.LowLevelProc _kbdProc;
    private readonly Win32.LowLevelProc _mouseProc;

    public Func<ushort, bool, bool, bool>? OnKeyEvent { get; set; }
    public Func<bool, bool>? OnMiddleButtonEvent { get; set; }

    public bool KeyboardHookActive => _kbdHook != IntPtr.Zero;
    public bool MouseHookActive => _mouseHook != IntPtr.Zero;

    public InputHooks()
    {
        _kbdProc = KeyboardProc;
        _mouseProc = MouseProc;
    }

    public void Install(bool keyboard, bool mouse)
    {
        IntPtr module = GetModuleHandleSafe();
        if (keyboard && _kbdHook == IntPtr.Zero)
            _kbdHook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _kbdProc, module, 0);
        else if (!keyboard && _kbdHook != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_kbdHook);
            _kbdHook = IntPtr.Zero;
        }

        if (mouse && _mouseHook == IntPtr.Zero)
            _mouseHook = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _mouseProc, module, 0);
        else if (!mouse && _mouseHook != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }

    /// <summary>
    /// Re-installs keyboard (and mouse) hooks at chain head so MouseChord intercepts RAlt,
    /// MButton, and Ctrl+V ahead of UU Remote (GameViewer.exe).
    /// </summary>
    public void RefreshPriority(bool keyboard, bool mouse)
    {
        IntPtr module = GetModuleHandleSafe();
        if (keyboard)
        {
            var next = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _kbdProc, module, 0);
            if (next != IntPtr.Zero)
            {
                if (_kbdHook != IntPtr.Zero) Win32.UnhookWindowsHookEx(_kbdHook);
                _kbdHook = next;
            }
        }
        if (mouse)
        {
            var next = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, _mouseProc, module, 0);
            if (next != IntPtr.Zero)
            {
                if (_mouseHook != IntPtr.Zero) Win32.UnhookWindowsHookEx(_mouseHook);
                _mouseHook = next;
            }
        }
    }

    private static IntPtr GetModuleHandleSafe()
    {
        using var proc = Process.GetCurrentProcess();
        using var mod = proc.MainModule;
        return Win32.GetModuleHandle(mod?.ModuleName);
    }

    private IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);

            // Never intercept our own synthetic SendInput events
            if (info.dwExtraInfo == Win32.OwnExtraInfo)
                return Win32.CallNextHookEx(_kbdHook, nCode, wParam, lParam);

            int msg = wParam.ToInt32();
            bool isDown = msg is Win32.WM_KEYDOWN or Win32.WM_SYSKEYDOWN;
            bool isUp = msg is Win32.WM_KEYUP or Win32.WM_SYSKEYUP;

            if (isDown || isUp)
            {
                ushort vk = NormalizeVk((ushort)info.vkCode, info.flags);
                bool injected = (info.flags & Win32.LLKHF_INJECTED) != 0;
                if (OnKeyEvent is { } handler && handler(vk, isDown, injected))
                    return (IntPtr)1;
            }
        }
        return Win32.CallNextHookEx(_kbdHook, nCode, wParam, lParam);
    }

    private IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg is Win32.WM_MBUTTONDOWN or Win32.WM_MBUTTONUP)
            {
                var info = Marshal.PtrToStructure<Win32.MSLLHOOKSTRUCT>(lParam);
                if (info.dwExtraInfo != Win32.OwnExtraInfo)
                {
                    bool isDown = msg == Win32.WM_MBUTTONDOWN;
                    if (OnMiddleButtonEvent is { } handler && handler(isDown))
                        return (IntPtr)1;
                }
            }
        }
        return Win32.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private static ushort NormalizeVk(ushort vk, uint flags)
    {
        bool ext = (flags & Win32.LLKHF_EXTENDED) != 0;
        if (vk == Win32.VK_MENU) return ext ? Win32.VK_RMENU : Win32.VK_LMENU;
        if (vk == Win32.VK_CONTROL) return ext ? Win32.VK_RCONTROL : Win32.VK_LCONTROL;
        return vk;
    }

    public void Dispose()
    {
        if (_kbdHook != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_kbdHook);
            _kbdHook = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
    }
}
