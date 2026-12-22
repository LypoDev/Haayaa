using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace Haayaa.TrayMenuCheck;

/// <summary>Appels Win32 : fenêtres, premier plan, souris et clavier.</summary>
internal static class Native
{
    public const ushort VK_RETURN = 0x0D;
    public const ushort VK_ESCAPE = 0x1B;
    public const ushort VK_DOWN = 0x28;
    public const uint WM_CLOSE = 0x0010;
    public const uint WM_CONTEXTMENU = 0x007B;
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint EVENT_OBJECT_SHOW = 0x8002;
    public const uint EVENT_OBJECT_HIDE = 0x8003;

    private const uint GA_ROOT = 2;
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOPMOST = 0x8;
    private const long WS_EX_TOOLWINDOW = 0x80;
    private const uint MOUSE_LEFTDOWN = 0x0002;
    private const uint MOUSE_LEFTUP = 0x0004;
    private const uint MOUSE_RIGHTDOWN = 0x0008;
    private const uint MOUSE_RIGHTUP = 0x0010;
    private const uint KEY_UP = 0x0002;
    private static readonly IntPtr PerMonitorAwareV2 = new(-4);

    public delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    private delegate bool EnumProc(IntPtr hwnd, IntPtr param);

    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);

    [DllImport("user32.dll")]
    public static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string? cls, string? title);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);

    public static void UsePhysicalPixels() => SetProcessDpiAwarenessContext(PerMonitorAwareV2);

    /// <summary>Fenêtres visibles de premier niveau, de l'avant vers l'arrière.</summary>
    public static List<IntPtr> VisibleWindows()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && GetWindowRect(h, out var r) && r is { Width: > 0, Height: > 0 })
            {
                list.Add(h);
            }

            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Fenêtre de premier niveau qui recevrait un clic à cet endroit.</summary>
    public static IntPtr WindowAt(Point point) => GetAncestor(WindowFromPoint(point), GA_ROOT);

    /// <summary>Menu ou panneau : au premier rang et sans bouton dans la barre des tâches.</summary>
    public static bool IsPopup(IntPtr hwnd)
    {
        var ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        return (ex & WS_EX_TOPMOST) != 0 && (ex & WS_EX_TOOLWINDOW) != 0;
    }

    public static int PidOf(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        return (int)pid;
    }

    public static string TitleOf(IntPtr hwnd)
    {
        var b = new StringBuilder(256);
        GetWindowText(hwnd, b, b.Capacity);
        return b.ToString();
    }

    /// <summary>Fenêtre pour le journal : classe et programme.</summary>
    public static string Describe(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return "aucune fenêtre";
        }

        var b = new StringBuilder(256);
        GetClassName(hwnd, b, b.Capacity);
        var cls = b.ToString();
        if (cls.StartsWith("HwndWrapper[", StringComparison.Ordinal))
        {
            cls = "fenêtre WPF";
        }

        try
        {
            using var p = Process.GetProcessById(PidOf(hwnd));
            return $"{cls} ({p.ProcessName})";
        }
        catch (ArgumentException)
        {
            return $"{cls} (programme fermé)";
        }
    }

    public static void Click(int x, int y, bool right = false)
    {
        SetCursorPos(x, y);
        Thread.Sleep(250);
        Send(Mouse(right ? MOUSE_RIGHTDOWN : MOUSE_LEFTDOWN));
        Thread.Sleep(70);
        Send(Mouse(right ? MOUSE_RIGHTUP : MOUSE_LEFTUP));
    }

    public static void Press(ushort key)
    {
        Send(Key(key, 0));
        Thread.Sleep(40);
        Send(Key(key, KEY_UP));
        Thread.Sleep(120);
    }

    private static INPUT Mouse(uint flags) => new() { type = 0, u = new INPUTUNION { mi = new MOUSEINPUT { dwFlags = flags } } };

    private static INPUT Key(ushort key, uint flags) => new() { type = 1, u = new INPUTUNION { ki = new KEYBDINPUT { wVk = key, dwFlags = flags } } };

    private static void Send(INPUT input)
    {
        if (SendInput(1, [input], Marshal.SizeOf<INPUT>()) != 1)
        {
            throw new InvalidOperationException($"saisie simulée refusée par Windows (erreur {Marshal.GetLastWin32Error()})");
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc proc, IntPtr param);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;

        public readonly int Width => Right - Left;

        public readonly int Height => Bottom - Top;

        public override readonly string ToString() => $"{Width}×{Height} en ({Left}, {Top})";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUTUNION
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }
}
