using Haayaa.Native.Interop;

namespace Haayaa.Native.Input;

/// <summary>État instantané de la souris et du clavier (lecture asynchrone, indépendante du focus).</summary>
public static class InputState
{
    /// <summary>Position du curseur en pixels physiques (coordonnées écran).</summary>
    public static bool TryGetCursorPos(out POINT point) => User32.GetCursorPos(out point);

    public static bool IsLeftButtonDown() => IsDown(SwapButtons ? Win32.VK_RBUTTON : Win32.VK_LBUTTON);

    public static bool IsAnyMouseButtonDown() =>
        IsDown(Win32.VK_LBUTTON) || IsDown(Win32.VK_RBUTTON) || IsDown(Win32.VK_MBUTTON);

    public static bool IsShiftDown() => IsDown(Win32.VK_SHIFT);

    public static bool IsControlDown() => IsDown(Win32.VK_CONTROL);

    public static bool IsAltDown() => IsDown(Win32.VK_MENU);

    public static bool IsEscapeDown() => IsDown(Win32.VK_ESCAPE);

    /// <summary>Vrai si les boutons de la souris sont inversés (gauchers).</summary>
    private static bool SwapButtons => User32.GetSystemMetrics(23 /* SM_SWAPBUTTON */) != 0;

    private static bool IsDown(int vk) => (User32.GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>Fenêtre de premier niveau sous le curseur.</summary>
    public static IntPtr RootWindowAt(POINT p)
    {
        var hwnd = User32.WindowFromPoint(p);
        return hwnd == IntPtr.Zero ? IntPtr.Zero : User32.GetAncestor(hwnd, Win32.GA_ROOT);
    }

    /// <summary>Fenêtre ayant le focus clavier dans le thread au premier plan.</summary>
    public static IntPtr GetForegroundFocus()
    {
        var info = new GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<GUITHREADINFO>() };
        return User32.GetGUIThreadInfo(0, ref info) ? info.hwndFocus : IntPtr.Zero;
    }
}
