using System.Runtime.InteropServices;
using System.Text;

namespace Haayaa.Native.Interop;

/// <summary>Déclarations P/Invoke de gdi32.dll.</summary>
public static class Gdi32
{
    private const string Dll = "gdi32.dll";

    [DllImport(Dll)]
    public static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

    [DllImport(Dll)]
    public static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

    [DllImport(Dll)]
    public static extern int CombineRgn(IntPtr hrgnDst, IntPtr hrgnSrc1, IntPtr hrgnSrc2, int fnCombineMode);

    [DllImport(Dll)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteObject(IntPtr hObject);

    [DllImport(Dll)]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport(Dll)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport(Dll)]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport(Dll, SetLastError = true)]
    public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport(Dll)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);

    public const uint DIB_RGB_COLORS = 0;
    public const uint SRCCOPY = 0x00CC0020;
}

/// <summary>Déclarations P/Invoke de kernel32.dll.</summary>
public static class Kernel32
{
    private const string Dll = "kernel32.dll";

    [StructLayout(LayoutKind.Sequential)]
    public struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;

        public readonly ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [DllImport(Dll, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport(Dll, SetLastError = true)]
    public static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport(Dll, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr hObject);

    [DllImport(Dll, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport(Dll)]
    public static extern uint GetCurrentThreadId();

    [DllImport(Dll, CharSet = CharSet.Unicode, EntryPoint = "GetApplicationUserModelId")]
    private static extern int GetApplicationUserModelIdNative(IntPtr hProcess, ref uint length, StringBuilder? applicationUserModelId);

    /// <summary>
    /// Identifiant d'application (AUMID) que le processus tient de son paquet (application du Store ou MSIX, comme
    /// Claude), ou null pour un programme de bureau classique (APPMODEL_ERROR_NO_APPLICATION) ou inaccessible.
    /// </summary>
    public static string? GetPackageAppUserModelId(uint pid)
    {
        const int ERROR_INSUFFICIENT_BUFFER = 122;
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            uint length = 256; // APPLICATION_USER_MODEL_ID_MAX_LENGTH vaut 130
            var sb = new StringBuilder((int)length);
            var rc = GetApplicationUserModelIdNative(h, ref length, sb);
            if (rc == ERROR_INSUFFICIENT_BUFFER && length is > 0 and < 4096)
            {
                sb = new StringBuilder((int)length);
                rc = GetApplicationUserModelIdNative(h, ref length, sb);
            }

            return rc == 0 && sb.Length > 0 ? sb.ToString() : null;
        }
        catch (EntryPointNotFoundException)
        {
            return null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    /// <summary>Chemin complet de l'exécutable d'un processus (null si inaccessible).</summary>
    public static string? GetProcessImagePath(uint pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }
}

/// <summary>Déclarations P/Invoke de shcore.dll (DPI par moniteur).</summary>
public static class Shcore
{
    [DllImport("shcore.dll")]
    public static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
}

/// <summary>Déclarations P/Invoke de dwmapi.dll.</summary>
public static class Dwmapi
{
    private const string Dll = "dwmapi.dll";

    public const int DWMWA_NCRENDERING_POLICY = 2;
    public const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const int DWMWA_CLOAKED = 14;
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_BORDER_COLOR = 34;
    public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    public const int DWMWCP_DEFAULT = 0;
    public const int DWMWCP_DONOTROUND = 1;
    public const int DWMWCP_ROUND = 2;
    public const int DWMWCP_ROUNDSMALL = 3;

    /// <summary>Valeur de DWMWA_BORDER_COLOR : aucune bordure.</summary>
    public const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

    public const int DWMSBT_AUTO = 0;
    public const int DWMSBT_NONE = 1;
    public const int DWMSBT_MAINWINDOW = 2;      // Mica
    public const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylique
    public const int DWMSBT_TABBEDWINDOW = 4;    // Mica Alt

    [DllImport(Dll)]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport(Dll)]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport(Dll)]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport(Dll)]
    public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);

    [DllImport(Dll)]
    public static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
}

/// <summary>Déclarations P/Invoke de oleacc.dll (accessibilité MSAA).</summary>
public static class Oleacc
{
    public const uint OBJID_CLIENT = 0xFFFFFFFC;
    public static readonly Guid IID_IAccessible = new("618736E0-3C3D-11CF-810C-00AA00389B71");

    [DllImport("oleacc.dll")]
    public static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint dwId, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object? ppvObject);
}

/// <summary>Interface COM IAccessible (MSAA), déclarée manuellement pour éviter une dépendance à WinForms.</summary>
[ComImport]
[Guid("618736E0-3C3D-11CF-810C-00AA00389B71")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
public interface IAccessible
{
    [return: MarshalAs(UnmanagedType.IDispatch)]
    object get_accParent();

    int get_accChildCount();

    [return: MarshalAs(UnmanagedType.IDispatch)]
    object get_accChild(object varChild);

    [return: MarshalAs(UnmanagedType.BStr)]
    string get_accName(object varChild);

    [return: MarshalAs(UnmanagedType.BStr)]
    string get_accValue(object varChild);

    [return: MarshalAs(UnmanagedType.BStr)]
    string get_accDescription(object varChild);

    object get_accRole(object varChild);

    object get_accState(object varChild);

    [return: MarshalAs(UnmanagedType.BStr)]
    string get_accHelp(object varChild);

    int get_accHelpTopic([MarshalAs(UnmanagedType.BStr)] out string pszHelpFile, object varChild);

    [return: MarshalAs(UnmanagedType.BStr)]
    string get_accKeyboardShortcut(object varChild);

    object get_accFocus();

    object get_accSelection();

    [return: MarshalAs(UnmanagedType.BStr)]
    string get_accDefaultAction(object varChild);

    void accSelect(int flagsSelect, object varChild);

    void accLocation(out int pxLeft, out int pyTop, out int pcxWidth, out int pcyHeight, object varChild);

    object accNavigate(int navDir, object varStart);

    object accHitTest(int xLeft, int yTop);

    void accDoDefaultAction(object varChild);

    void put_accName(object varChild, [MarshalAs(UnmanagedType.BStr)] string szName);

    void put_accValue(object varChild, [MarshalAs(UnmanagedType.BStr)] string szValue);
}
