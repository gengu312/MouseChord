using System.Runtime.InteropServices;
using MouseChord.Win.Core;

namespace MouseChord.Win.Native;

public sealed class KeyEmitter
{
    private readonly object _lock = new();
    private readonly List<KeySpec> _heldKeys = [];

    private static void SendSingleKey(ushort vk, bool down, bool extended)
    {
        var input = new Win32.INPUT[1];
        input[0].type = Win32.INPUT_KEYBOARD;
        input[0].U.ki.wVk = vk;
        input[0].U.ki.wScan = (ushort)Win32.MapVirtualKey(vk, 0);
        input[0].U.ki.dwFlags = (down ? 0u : Win32.KEYEVENTF_KEYUP) | (extended ? Win32.KEYEVENTF_EXTENDEDKEY : 0u);
        input[0].U.ki.dwExtraInfo = Win32.OwnExtraInfo;
        Win32.SendInput(1, input, Marshal.SizeOf<Win32.INPUT>());
    }

    private static void SendBreakKey()
    {
        SendSingleKey(Win32.VK_BREAK_DUMMY, true, false);
        SendSingleKey(Win32.VK_BREAK_DUMMY, false, false);
    }

    /// <summary>
    /// Clears any stale modifier key-down state tracked by downstream hooks (e.g. WeType's
    /// GlobalKeyHook if it briefly refreshed above ours right before Right Alt was pressed),
    /// using a dummy break key first so releasing Alt never activates the foreground menu bar.
    /// </summary>
    public void ClearModifierKey(ushort vk, bool extended)
    {
        lock (_lock)
        {
            SendBreakKey();
            SendSingleKey(vk, false, extended);
            Thread.Sleep(12);
        }
    }

    public void TapChord(Chord chord)
    {
        lock (_lock)
        {
            foreach (var k in chord.Keys)
            {
                SendSingleKey(k.Vk, true, k.Extended);
                Thread.Sleep(10);
            }
            Thread.Sleep(30);
            if (chord.HasWinKey || chord.HasAltKey)
                SendBreakKey();
            for (int i = chord.Keys.Count - 1; i >= 0; i--)
            {
                var k = chord.Keys[i];
                SendSingleKey(k.Vk, false, k.Extended);
                Thread.Sleep(10);
            }
        }
    }

    public void BeginHold(Chord chord)
    {
        lock (_lock)
        {
            if (_heldKeys.Count > 0)
                ReleaseHeldLocked();

            foreach (var k in chord.Keys)
            {
                SendSingleKey(k.Vk, true, k.Extended);
                _heldKeys.Add(k);
                Thread.Sleep(10);
            }
        }
    }

    public void EndHold()
    {
        lock (_lock)
        {
            ReleaseHeldLocked();
        }
    }

    private void ReleaseHeldLocked()
    {
        if (_heldKeys.Count == 0) return;
        bool needBreak = _heldKeys.Any(k => k.Vk is Win32.VK_LWIN or Win32.VK_RWIN or Win32.VK_LMENU or Win32.VK_RMENU);
        if (needBreak)
            SendBreakKey();

        for (int i = _heldKeys.Count - 1; i >= 0; i--)
        {
            var k = _heldKeys[i];
            SendSingleKey(k.Vk, false, k.Extended);
            Thread.Sleep(10);
        }
        _heldKeys.Clear();
    }

    /// <summary>
    /// Sends Alt+V (which UU Remote maps to Command+V on macOS).
    /// </summary>
    public void SendAltV()
    {
        lock (_lock)
        {
            SendSingleKey(Win32.VK_LMENU, true, false);
            Thread.Sleep(12);
            SendSingleKey(Win32.VK_V, true, false);
            Thread.Sleep(20);
            SendSingleKey(Win32.VK_V, false, false);
            Thread.Sleep(12);
            SendSingleKey(Win32.VK_LMENU, false, false);
        }
    }

    public void ForceReleaseAll()
    {
        lock (_lock)
        {
            ReleaseHeldLocked();
        }
    }
}
