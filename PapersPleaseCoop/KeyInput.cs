using System;
using System.Runtime.InteropServices;

namespace PapersPleaseCoop;

/// Key presses read straight from Windows. In this game's IL2CPP build Unity's
/// Input.GetKeyDown(KeyCode.F1/F2/F3) answers "pressed" for any of those keys, so one press ran
/// several actions (seen in the log: F3 triggered both the F1 and the F2 action).
internal static class KeyInput
{
    public const int VK_LBUTTON = 0x01, VK_F1 = 0x70, VK_F2 = 0x71, VK_F3 = 0x72;

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    static readonly bool[] was = new bool[256];
    static readonly uint myPid = (uint)Environment.ProcessId;

    static bool GameFocused()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return false;
        GetWindowThreadProcessId(h, out uint pid);
        return pid == myPid;
    }

    /// True once per press. Call every frame for each key you use, so releases are seen.
    public static bool Pressed(int vk)
    {
        bool down = (GetAsyncKeyState(vk) & 0x8000) != 0 && GameFocused();
        bool pressed = down && !was[vk];
        was[vk] = down;
        return pressed;
    }
}
