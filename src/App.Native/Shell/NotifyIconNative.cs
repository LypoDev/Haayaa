using System.Runtime.InteropServices;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;
using Haayaa.Native.Windows;

namespace Haayaa.Native.Shell;

/// <summary>Événement souris/clavier sur l'icône de notification.</summary>
public enum NotifyIconEvent
{
    LeftClick,
    DoubleClick,
    ContextMenu,
    BalloonClicked,
}

/// <summary>
/// Icône de la zone de notification (Shell_NotifyIcon, NOTIFYICON_VERSION_4), sans WinForms.
/// Les messages arrivent sur la <see cref="MessageWindow"/> ; l'icône est recréée si l'Explorateur redémarre.
/// Les « bulles » (NIF_INFO) sont affichées par Windows 10/11 comme des notifications.
/// </summary>
public sealed class NotifyIconNative : IDisposable
{
    private const uint WM_TRAYCALLBACK = Win32.WM_APP + 0x31;
    private const uint NIM_ADD = 0;
    private const uint NIM_MODIFY = 1;
    private const uint NIM_DELETE = 2;
    private const uint NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x01;
    private const uint NIF_ICON = 0x02;
    private const uint NIF_TIP = 0x04;
    private const uint NIF_INFO = 0x10;
    private const uint NIF_SHOWTIP = 0x80;
    private const uint NOTIFYICON_VERSION_4 = 4;
    private const uint NIIF_USER = 0x04;
    private const uint NIIF_LARGE_ICON = 0x20;
    private const uint NIIF_RESPECT_QUIET_TIME = 0x80;
    private const uint NIN_SELECT = Win32.WM_USER + 0;
    private const uint NIN_KEYSELECT = Win32.WM_USER + 1;
    private const uint NIN_BALLOONUSERCLICK = Win32.WM_USER + 5;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public uint dwState;
        public uint dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public uint uVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    private readonly MessageWindow _window;
    private readonly uint _id;
    private readonly string _iconPath;
    private IntPtr _smallIcon;
    private IntPtr _largeIcon;
    private string _tooltip;
    private bool _added;
    private bool _disposed;

    public NotifyIconNative(MessageWindow window, string iconPath, string tooltip, uint id = 1)
    {
        _window = window;
        _iconPath = iconPath;
        _tooltip = tooltip;
        _id = id;
        LoadIcons();
        _window.MessageReceived += OnMessage;
        _window.TaskbarCreated += OnTaskbarCreated;
    }

    /// <summary>Clic, double-clic, menu contextuel (coordonnées écran du point d'ancrage).</summary>
    public event Action<NotifyIconEvent, POINT>? Activated;

    public bool IsVisible => _added;

    public void Show()
    {
        if (_disposed || _added)
        {
            return;
        }

        var data = CreateData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        if (_added)
        {
            data.uVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIcon(NIM_SETVERSION, ref data);
        }
    }

    /// <summary>
    /// Inscrit de nouveau l'icône (sans la retirer) : utile quand une autre zone de notification vient d'apparaître,
    /// comme celle du dock, qui ne connaît pas encore les icônes existantes.
    /// </summary>
    public void Reannounce()
    {
        if (_disposed || !_added)
        {
            return;
        }

        var data = CreateData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        if (!Shell_NotifyIcon(NIM_ADD, ref data))
        {
            // Icône déjà connue de cette zone de notification : simple mise à jour.
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }

        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
    }

    public void Hide()
    {
        if (!_added)
        {
            return;
        }

        var data = CreateData(0);
        Shell_NotifyIcon(NIM_DELETE, ref data);
        _added = false;
    }

    public void SetTooltip(string tooltip)
    {
        _tooltip = tooltip;
        if (_added)
        {
            var data = CreateData(NIF_TIP | NIF_SHOWTIP);
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }
    }

    /// <summary>Affiche une notification (bulle convertie en notification Windows).</summary>
    public bool ShowBalloon(string title, string text, bool respectQuietTime = true)
    {
        if (!_added)
        {
            Show();
        }

        if (!_added)
        {
            return false;
        }

        var data = CreateData(NIF_INFO);
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(string.IsNullOrEmpty(text) ? " " : text, 255);
        data.dwInfoFlags = NIIF_USER | NIIF_LARGE_ICON | (respectQuietTime ? NIIF_RESPECT_QUIET_TIME : 0);
        data.hBalloonIcon = _largeIcon;
        return Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private NOTIFYICONDATA CreateData(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window.Handle,
        uID = _id,
        uFlags = flags,
        uCallbackMessage = WM_TRAYCALLBACK,
        hIcon = _smallIcon,
        szTip = Truncate(_tooltip, 127),
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    private void LoadIcons()
    {
        var dpi = User32.GetDpiForSystem();
        var small = User32.GetSystemMetricsForDpi(Win32.SM_CXSMICON, dpi);
        var large = Math.Max(32, User32.GetSystemMetricsForDpi(Win32.SM_CXICON, dpi));
        _smallIcon = User32.LoadImage(IntPtr.Zero, _iconPath, Win32.IMAGE_ICON, small, small, Win32.LR_LOADFROMFILE);
        _largeIcon = User32.LoadImage(IntPtr.Zero, _iconPath, Win32.IMAGE_ICON, large * 2, large * 2, Win32.LR_LOADFROMFILE);
        if (_largeIcon == IntPtr.Zero)
        {
            _largeIcon = User32.LoadImage(IntPtr.Zero, _iconPath, Win32.IMAGE_ICON, large, large, Win32.LR_LOADFROMFILE);
        }
    }

    private bool OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != WM_TRAYCALLBACK)
        {
            return false;
        }

        // NOTIFYICON_VERSION_4 : LOWORD(lParam) = événement, HIWORD(lParam) = identifiant, wParam = point d'ancrage.
        var evt = (uint)Win32.LoWordU(lParam);
        var anchor = new POINT((short)((long)wParam & 0xFFFF), (short)(((long)wParam >> 16) & 0xFFFF));
        switch (evt)
        {
            case NIN_SELECT:
            case NIN_KEYSELECT:
            case Win32.WM_LBUTTONUP:
                Activated?.Invoke(NotifyIconEvent.LeftClick, anchor);
                break;
            case Win32.WM_LBUTTONDBLCLK:
                Activated?.Invoke(NotifyIconEvent.DoubleClick, anchor);
                break;
            case Win32.WM_CONTEXTMENU:
                Activated?.Invoke(NotifyIconEvent.ContextMenu, anchor);
                break;
            case NIN_BALLOONUSERCLICK:
                Activated?.Invoke(NotifyIconEvent.BalloonClicked, anchor);
                break;
        }

        return true;
    }

    private void OnTaskbarCreated()
    {
        // L'Explorateur a redémarré : l'icône a disparu, on la recrée.
        if (!_disposed && _added)
        {
            _added = false;
            _ = RecreateAsync();
        }
    }

    /// <summary>
    /// Recrée l'icône, avec quelques nouvelles tentatives : juste après son redémarrage, l'Explorateur peut ne pas
    /// encore répondre (Shell_NotifyIcon échoue alors), et sans icône l'application n'a plus de menu.
    /// </summary>
    private async Task RecreateAsync()
    {
        for (var attempt = 1; attempt <= 5 && !_disposed; attempt++)
        {
            Show();
            if (_added)
            {
                Log.Info($"[icône] Explorateur redémarré : icône de notification recréée (tentative {attempt})");
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(attempt));
        }

        if (!_disposed)
        {
            Log.Warn("[icône] Explorateur redémarré : impossible de recréer l'icône de notification");
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Hide();
        _disposed = true;
        _window.MessageReceived -= OnMessage;
        _window.TaskbarCreated -= OnTaskbarCreated;
        if (_smallIcon != IntPtr.Zero)
        {
            User32.DestroyIcon(_smallIcon);
        }

        if (_largeIcon != IntPtr.Zero)
        {
            User32.DestroyIcon(_largeIcon);
        }
    }
}
