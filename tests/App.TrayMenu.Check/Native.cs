using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace Haayaa.TrayMenuCheck;

/// <summary>Appels Win32 : fenêtres, premier plan, souris et clavier.</summary>
internal static class Native
{
    public const ushort VK_RETURN = 0x0D;
    public const ushort VK_ALT = 0x12;
    public const ushort VK_ESCAPE = 0x1B;
    public const ushort VK_DOWN = 0x28;
    public const ushort VK_WINDOWS = 0x5B;
    public const ushort VK_F4 = 0x73;
    public const uint WM_CLOSE = 0x0010;
    public const uint WM_CONTEXTMENU = 0x007B;
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint EVENT_OBJECT_SHOW = 0x8002;
    public const uint EVENT_OBJECT_HIDE = 0x8003;
    public const string DialogClass = "#32770";

    private const uint GA_ROOT = 2;
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const long WS_MINIMIZEBOX = 0x20000;
    private const long WS_EX_TOPMOST = 0x8;
    private const long WS_EX_TOOLWINDOW = 0x80;
    private const int SW_SHOWMINNOACTIVE = 7;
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

    /// <summary>Bureau, qui appartient à l'Explorateur.</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetShellWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(string? cls, string? title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", EntryPoint = "SetCursorPos")]
    public static extern bool MoveMouse(int x, int y);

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
    public static IntPtr WindowAt(int x, int y) => GetAncestor(WindowFromPoint(new Point(x, y)), GA_ROOT);

    /// <summary>
    /// Écarte ce que la machine d'essai ouvre toute seule (terminal, message de Windows) : ces fenêtres couvrent le bureau,
    /// et Windows peut en faire passer une devant quand une autre se ferme. Une boîte de dialogue ne se réduit pas : elle
    /// est fermée, même si elle vient de l'essai. Les fenêtres de <paramref name="app"/> restent. Renvoie faux s'il n'y
    /// avait rien à écarter.
    /// </summary>
    public static bool UncoverDesktop(int app)
    {
        var found = false;
        foreach (var h in VisibleWindows())
        {
            var pid = PidOf(h);
            if (pid == app || IsIconic(h))
            {
                continue;
            }

            if (pid != Environment.ProcessId && (GetWindowLongPtr(h, GWL_STYLE).ToInt64() & WS_MINIMIZEBOX) != 0)
            {
                Console.WriteLine($"Fenêtre réduite : {Describe(h)}");
                ShowWindowAsync(h, SW_SHOWMINNOACTIVE);
                Thread.Sleep(500);
                found = true;
            }
            else if (ClassOf(h) == DialogClass)
            {
                Console.WriteLine($"Boîte de dialogue fermée : {Describe(h)}");
                PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                Thread.Sleep(500);
                found = true;
            }
        }

        return found;
    }

    /// <summary>
    /// Point du bureau que rien ne couvre, à droite des icônes, sur un widget ou en dehors. Un widget passe devant les
    /// icônes dès que la souris est dessus : c'est alors lui qui reçoit le clic, et l'application active le reste.
    /// </summary>
    public static (int X, int Y) DesktopPoint(bool onWidget, int app)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            for (var y = GetSystemMetrics(1) - 80; y > 100; y -= 60)
            {
                for (var x = GetSystemMetrics(0) - 60; x > 500; x -= 60)
                {
                    if (IsDesktop(x, y))
                    {
                        MoveMouse(x, y);
                        Thread.Sleep(250);
                        if (IsDesktop(x, y) != onWidget)
                        {
                            return (x, y);
                        }
                    }
                }
            }

            // Une fenêtre a pu s'ouvrir par-dessus depuis le début de l'essai, sans passer au premier plan.
            if (!UncoverDesktop(app))
            {
                break;
            }
        }

        throw new InvalidOperationException(onWidget ? "aucun widget visible" : "le bureau est entièrement couvert");

        static bool IsDesktop(int x, int y) =>
            ClassOf(WindowFromPoint(new Point(x, y))) is "SysListView32" or "SHELLDLL_DefView" or "Progman" or "WorkerW";
    }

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

        var cls = ClassOf(hwnd);
        return $"{(cls.StartsWith("HwndWrapper[", StringComparison.Ordinal) ? "fenêtre WPF" : cls)} ({ProgramOf(hwnd)})";
    }

    public static string ClassOf(IntPtr hwnd)
    {
        var b = new StringBuilder(256);
        GetClassName(hwnd, b, b.Capacity);
        return b.ToString();
    }

    public static string ProgramOf(IntPtr hwnd)
    {
        try
        {
            using var p = Process.GetProcessById(PidOf(hwnd));
            return p.ProcessName;
        }
        catch (ArgumentException)
        {
            return "programme fermé";
        }
    }

    public static void Click(int x, int y, bool right = false)
    {
        MoveMouse(x, y);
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

    public static void PressAltF4()
    {
        Send(Key(VK_ALT, 0));
        Press(VK_F4);
        Send(Key(VK_ALT, KEY_UP));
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
    private static extern bool ShowWindowAsync(IntPtr hwnd, int command);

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
