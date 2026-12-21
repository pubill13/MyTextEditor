using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

// Queue real window messages for this UI thread only. WPF focus can be on our
// test control even while an unrelated application owns the foreground desktop.
internal static class TestKeyboard
{
    public static void Press(Key key, Key modifier = Key.None)
    {
        var target = GetFocus();
        if (target == 0 || GetWindowThreadProcessId(target, out var pid) != GetCurrentThreadId() || pid != Environment.ProcessId)
            throw new InvalidOperationException("No focused test window on this thread");
        var saved = new byte[256];
        if (!GetKeyboardState(saved)) throw new InvalidOperationException("Cannot read test keyboard state");
        var keys = new byte[256];
        if (modifier != Key.None)
        {
            keys[KeyInterop.VirtualKeyFromKey(modifier)] = 0x80;
            keys[modifier switch { Key.LeftShift => 0x10, Key.LeftCtrl => 0x11, _ => throw new ArgumentException(nameof(modifier)) }] = 0x80;
        }

        var vk = KeyInterop.VirtualKeyFromKey(key);
        var flags = 1 | (int)MapVirtualKey((uint)vk, 0) << 16;
        try
        {
            Send(0x100, flags, 0x80); // WM_KEYDOWN
            Send(0x101, flags | unchecked((int)0xc0000000), 0); // WM_KEYUP
        }
        finally
        {
            if (!SetKeyboardState(saved)) throw new InvalidOperationException("Cannot restore test keyboard state");
        }

        void Send(uint message, int parameter, byte state)
        {
            keys[vk] = state;
            if (!SetKeyboardState(keys) || !PostMessage(target, message, vk, parameter))
                throw new InvalidOperationException($"Cannot deliver {key} to the focused test window");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState([Out] byte[] keys);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] keys);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window, uint message, nint key, nint parameter);
}
