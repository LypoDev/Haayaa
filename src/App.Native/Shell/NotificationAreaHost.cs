using System.Runtime.InteropServices;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;
using Haayaa.Native.Windows;

namespace Haayaa.Native.Shell;

/// <summary>Action de la souris sur une icône de notification, à transmettre à son application.</summary>
public enum TrayMouseAction
{
    LeftDown,
    LeftDoubleClick,
    LeftUp,
    RightDown,
    RightUp,
    MiddleDown,
    MiddleUp,
    Move,
}

/// <summary>Icône d'une application dans la zone de notification (copie des dernières données reçues).</summary>
/// <param name="Key">Identité de l'icône : GUID, ou fenêtre + identifiant.</param>
/// <param name="Version">Version du protocole demandée par l'application (NIM_SETVERSION : 0, 3 ou 4).</param>
/// <param name="Order">Ordre d'apparition (stable, pour l'affichage).</param>
public sealed record TrayIconData(
    string Key,
    IntPtr OwnerWindow,
    uint Id,
    Guid? Guid,
    uint CallbackMessage,
    uint Version,
    string Tooltip,
    PixelImage? Icon,
    bool IsHidden,
    uint ProcessId,
    string? ExecutablePath,
    long Order);

/// <summary>
/// Zone de notification du dock (icônes des applications en arrière-plan) quand il remplace la barre des tâches.
/// <para>
/// Les applications appellent Shell_NotifyIcon, qui envoie un WM_COPYDATA à la première fenêtre de classe
/// « Shell_TrayWnd » trouvée (FindWindow, dans l'ordre d'empilement). Cette classe crée une telle fenêtre, invisible et
/// placée au-dessus de celle de l'Explorateur : elle lit les icônes puis <b>retransmet chaque message à l'Explorateur</b>,
/// qui garde ainsi un état complet (sa barre retrouve toutes ses icônes dès que Haayaa s'arrête, même brutalement).
/// Les autres messages adressés à la barre des tâches (barres d'application, commandes…) sont transmis tels quels.
/// </para>
/// <para>
/// La fenêtre vit sur son propre thread (boucle de messages Win32) : une interface occupée ne fait jamais attendre
/// les applications. Les événements sont déclenchés sur ce thread : les abonnés doivent repasser sur le leur.
/// </para>
/// </summary>
public sealed class NotificationAreaHost : IDisposable
{
    public const string TrayClassName = "Shell_TrayWnd";

    private const uint TrayDataSignature = 0x34753423;
    private const int TrayDataSize = 964; // TRAYNOTIFYDATAW : signature, message, NOTIFYICONDATAW au format 32 bits
    private const int OffsetHwnd = 12;
    private const int OffsetId = 16;
    private const int OffsetFlags = 20;
    private const int OffsetCallback = 24;
    private const int OffsetIcon = 28;
    private const int OffsetTip = 32;
    private const int OffsetState = 288;
    private const int OffsetStateMask = 292;
    private const int OffsetVersion = 808;
    private const int OffsetGuid = 944;

    private const uint NIM_ADD = 0;
    private const uint NIM_MODIFY = 1;
    private const uint NIM_DELETE = 2;
    private const uint NIM_SETFOCUS = 3;
    private const uint NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x01;
    private const uint NIF_ICON = 0x02;
    private const uint NIF_TIP = 0x04;
    private const uint NIF_STATE = 0x08;
    private const uint NIF_GUID = 0x20;
    private const uint NIS_HIDDEN = 0x01;
    private const uint NIN_SELECT = Win32.WM_USER + 0;

    private const uint WM_COPYDATA = 0x004A;
    private const uint WM_MBUTTONDOWN = 0x0207;
    private const uint WmBroadcast = Win32.WM_APP + 1;
    private const uint WmStop = Win32.WM_APP + 2;
    private const uint WmApplyBounds = Win32.WM_APP + 3;
    private const uint ISMEX_SEND = 0x1;
    private const uint ISMEX_NOTIFY = 0x2;
    private const uint ISMEX_CALLBACK = 0x4;
    private static readonly UIntPtr TimerId = new(1);

    private readonly object _lock = new();
    private readonly Dictionary<string, TrayIconData> _icons = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, string?> _processPaths = new();
    private readonly ManualResetEventSlim _ready = new();
    private Thread? _thread;
    private TrayWindow? _window;
    private IntPtr _explorerTray;
    private RECT _bounds;
    private long _order;
    private DateTime _rebroadcastAt = DateTime.MaxValue;
    private bool _notFirstLogged;
    private volatile bool _stopping;

    /// <summary>Une icône a été ajoutée ou modifiée (thread de la zone de notification).</summary>
    public event Action<TrayIconData>? IconChanged;

    /// <summary>Une icône a disparu (clé ; thread de la zone de notification).</summary>
    public event Action<string>? IconRemoved;

    public bool IsRunning => _window is { IsAlive: true } && !_stopping;

    /// <summary>Crée la fenêtre et invite les applications à y inscrire leurs icônes. Renvoie faux en cas d'échec.</summary>
    public bool Start()
    {
        if (_thread is not null)
        {
            return IsRunning;
        }

        _thread = new Thread(Run) { IsBackground = true, Name = "Haayaa.NotificationArea" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
        return IsRunning;
    }

    /// <summary>Icônes actuelles, dans l'ordre d'apparition.</summary>
    public IReadOnlyList<TrayIconData> GetIcons()
    {
        lock (_lock)
        {
            return _icons.Values.OrderBy(i => i.Order).ToList();
        }
    }

    /// <summary>
    /// Position annoncée pour la « barre des tâches » (celle du dock) : certains composants lisent le rectangle de la
    /// fenêtre Shell_TrayWnd pour placer leurs fenêtres. La fenêtre reste invisible.
    /// </summary>
    public void SetBounds(RECT bounds)
    {
        _bounds = bounds;
        if (_window is { IsAlive: true } w)
        {
            User32.PostMessage(w.Handle, WmApplyBounds, IntPtr.Zero, IntPtr.Zero);
        }
    }

    /// <summary>
    /// Transmet une action de la souris à l'application propriétaire de l'icône, comme le ferait l'Explorateur.
    /// À appeler depuis le thread qui a reçu le clic (autorisation de passer au premier plan).
    /// </summary>
    public static void Send(TrayIconData icon, TrayMouseAction action)
    {
        if (icon.CallbackMessage == 0 || !User32.IsWindow(icon.OwnerWindow))
        {
            return;
        }

        // L'application peut afficher son menu ou sa fenêtre au premier plan.
        if (action != TrayMouseAction.Move)
        {
            User32.AllowSetForegroundWindow(icon.ProcessId);
        }

        User32.GetCursorPos(out var pt);
        switch (action)
        {
            case TrayMouseAction.LeftDown:
                Post(Win32.WM_LBUTTONDOWN);
                break;
            case TrayMouseAction.LeftDoubleClick:
                Post(Win32.WM_LBUTTONDBLCLK);
                break;
            case TrayMouseAction.LeftUp:
                Post(Win32.WM_LBUTTONUP);
                if (icon.Version >= 3)
                {
                    Post(NIN_SELECT); // documenté pour la version 4, envoyé aussi en version 3 par l'Explorateur
                }

                break;
            case TrayMouseAction.RightDown:
                Post(Win32.WM_RBUTTONDOWN);
                break;
            case TrayMouseAction.RightUp:
                Post(Win32.WM_RBUTTONUP);
                if (icon.Version >= 3)
                {
                    Post(Win32.WM_CONTEXTMENU);
                }

                break;
            case TrayMouseAction.MiddleDown:
                Post(WM_MBUTTONDOWN);
                break;
            case TrayMouseAction.MiddleUp:
                Post(Win32.WM_MBUTTONUP);
                break;
            case TrayMouseAction.Move:
                Post(Win32.WM_MOUSEMOVE);
                break;
        }

        void Post(uint message)
        {
            IntPtr wParam;
            IntPtr lParam;
            if (icon.Version >= 4)
            {
                // NOTIFYICON_VERSION_4 : wParam = point d'ancrage, lParam = événement | identifiant << 16.
                wParam = new IntPtr((long)(uint)((pt.Y << 16) | (pt.X & 0xFFFF)));
                lParam = new IntPtr((long)((icon.Id & 0xFFFF) << 16) | (message & 0xFFFF));
            }
            else
            {
                wParam = new IntPtr(icon.Id);
                lParam = new IntPtr(message);
            }

            User32.PostMessage(icon.OwnerWindow, icon.CallbackMessage, wParam, lParam);
        }
    }

    public void Dispose()
    {
        if (_thread is null || _stopping)
        {
            return;
        }

        var wasRunning = IsRunning;
        _stopping = true;
        if (_window is { IsAlive: true } w)
        {
            User32.PostMessage(w.Handle, WmStop, IntPtr.Zero, IntPtr.Zero);
        }

        if (Thread.CurrentThread != _thread)
        {
            _thread.Join(TimeSpan.FromSeconds(3));
        }

        lock (_lock)
        {
            _icons.Clear();
        }

        if (wasRunning)
        {
            // L'Explorateur a reçu tous les messages ; on invite tout de même les applications à se réinscrire auprès
            // de lui, au cas où l'une aurait mémorisé notre fenêtre.
            BroadcastTaskbarCreated();
        }
    }

    // ------------------------------------------------------------------ Thread de la fenêtre

    private void Run()
    {
        try
        {
            _explorerTray = WindowsTaskbar.Primary;
            _window = new TrayWindow(this);
            var h = _window.Handle;
            User32.ChangeWindowMessageFilterEx(h, WM_COPYDATA, Win32.MSGFLT_ALLOW, IntPtr.Zero);
            User32.ChangeWindowMessageFilterEx(h, MessageWindow.WM_TASKBARCREATED, Win32.MSGFLT_ALLOW, IntPtr.Zero);
            ApplyBounds();
            EnsureFirst();
            Native.SetTimer(h, TimerId, 2000, IntPtr.Zero);
            Log.Info($"[notification] zone de notification du dock active (barre de l'Explorateur : 0x{_explorerTray.ToInt64():X})");
        }
        catch (Exception ex)
        {
            Log.Error("[notification] création de la zone de notification impossible", ex);
            _window = null;
            _ready.Set();
            return;
        }

        _ready.Set();
        User32.PostMessage(_window.Handle, WmBroadcast, IntPtr.Zero, IntPtr.Zero);
        while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }

        Log.Info("[notification] zone de notification du dock arrêtée");
    }

    private IntPtr HandleMessage(TrayWindow window, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_COPYDATA:
                return OnCopyData(wParam, lParam);
            case Win32.WM_TIMER:
                OnTimer();
                return IntPtr.Zero;
            case WmBroadcast:
                BroadcastTaskbarCreated();
                return IntPtr.Zero;
            case WmApplyBounds:
                ApplyBounds();
                return IntPtr.Zero;
            case WmStop:
                Native.KillTimer(window.Handle, TimerId);
                window.Destroy();
                return IntPtr.Zero;
            case Win32.WM_DESTROY:
                Native.PostQuitMessage(0);
                return IntPtr.Zero;
        }

        if (msg == MessageWindow.WM_TASKBARCREATED && msg != 0)
        {
            OnForeignTaskbarCreated();
            return IntPtr.Zero;
        }

        // Commandes et messages privés destinés à la barre des tâches : pour l'Explorateur.
        if (msg == Win32.WM_COMMAND || msg == Win32.WM_SYSCOMMAND || (msg >= Win32.WM_USER && msg < Win32.WM_APP))
        {
            return Forward(msg, wParam, lParam);
        }

        return User32.DefWindowProc(window.Handle, msg, wParam, lParam);
    }

    private IntPtr OnCopyData(IntPtr wParam, IntPtr lParam)
    {
        if (lParam == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var cds = Marshal.PtrToStructure<COPYDATASTRUCT>(lParam);
        if (cds.dwData != new IntPtr(1) || cds.lpData == IntPtr.Zero)
        {
            // Barres d'application (0), position d'une icône (3)… : l'Explorateur répond.
            return Forward(WM_COPYDATA, wParam, lParam);
        }

        var handled = false;
        try
        {
            handled = OnTrayData(cds.lpData, cds.cbData);
        }
        catch (Exception ex)
        {
            Log.Debug("[notification] message d'icône illisible : " + ex.Message);
        }

        // L'Explorateur reçoit tout : son état reste complet pour le jour où Haayaa s'arrête.
        Forward(WM_COPYDATA, wParam, lParam);
        return handled ? new IntPtr(1) : IntPtr.Zero;
    }

    private bool OnTrayData(IntPtr p, int size)
    {
        if (size < TrayDataSize || (uint)Marshal.ReadInt32(p, 0) != TrayDataSignature)
        {
            return false;
        }

        var message = (uint)Marshal.ReadInt32(p, 4);
        var hwnd = new IntPtr(Marshal.ReadInt32(p, OffsetHwnd)); // poignée 32 bits, étendue avec son signe
        var id = (uint)Marshal.ReadInt32(p, OffsetId);
        var flags = (uint)Marshal.ReadInt32(p, OffsetFlags);
        Guid? guid = null;
        if ((flags & NIF_GUID) != 0)
        {
            var bytes = new byte[16];
            Marshal.Copy(p + OffsetGuid, bytes, 0, 16);
            var g = new Guid(bytes);
            guid = g == Guid.Empty ? null : g;
        }

        TrayIconData? existing;
        lock (_lock)
        {
            existing = Find(hwnd, id, guid);
        }

        switch (message)
        {
            case NIM_ADD:
            case NIM_MODIFY:
            {
                if (message == NIM_MODIFY && existing is null)
                {
                    return false; // inconnue : l'application l'ajoutera (NIM_ADD)
                }

                var owner = hwnd != IntPtr.Zero ? hwnd : existing?.OwnerWindow ?? IntPtr.Zero;
                var pid = existing?.ProcessId ?? 0;
                if (pid == 0 && owner != IntPtr.Zero)
                {
                    User32.GetWindowThreadProcessId(owner, out pid);
                }

                var data = new TrayIconData(
                    Key: existing?.Key ?? KeyOf(hwnd, id, guid),
                    OwnerWindow: owner,
                    Id: hwnd != IntPtr.Zero ? id : existing?.Id ?? id,
                    Guid: guid ?? existing?.Guid,
                    CallbackMessage: (flags & NIF_MESSAGE) != 0 ? (uint)Marshal.ReadInt32(p, OffsetCallback) : existing?.CallbackMessage ?? 0,
                    Version: existing?.Version ?? 0,
                    Tooltip: (flags & NIF_TIP) != 0 ? ReadString(p + OffsetTip, 128) : existing?.Tooltip ?? string.Empty,
                    Icon: (flags & NIF_ICON) != 0 ? ShellIcons.FromHIcon(new IntPtr(Marshal.ReadInt32(p, OffsetIcon))) : existing?.Icon,
                    IsHidden: ReadHidden(p, flags, existing?.IsHidden ?? false),
                    ProcessId: pid,
                    ExecutablePath: existing?.ExecutablePath ?? ProcessPath(pid),
                    Order: existing?.Order ?? Interlocked.Increment(ref _order));
                lock (_lock)
                {
                    _icons[data.Key] = data;
                }

                if (existing is null)
                {
                    Log.Debug($"[notification] icône ajoutée : {Path.GetFileName(data.ExecutablePath ?? "?")} « {data.Tooltip} »");
                }

                IconChanged?.Invoke(data);
                return true;
            }

            case NIM_DELETE:
                if (existing is null)
                {
                    return false;
                }

                lock (_lock)
                {
                    _icons.Remove(existing.Key);
                }

                IconRemoved?.Invoke(existing.Key);
                return true;

            case NIM_SETVERSION:
            {
                if (existing is null)
                {
                    return false;
                }

                var updated = existing with { Version = (uint)Marshal.ReadInt32(p, OffsetVersion) };
                lock (_lock)
                {
                    _icons[updated.Key] = updated;
                }

                IconChanged?.Invoke(updated);
                return true;
            }

            case NIM_SETFOCUS:
                return existing is not null;

            default:
                return false;
        }
    }

    private TrayIconData? Find(IntPtr hwnd, uint id, Guid? guid)
    {
        if (_icons.TryGetValue(KeyOf(hwnd, id, guid), out var found))
        {
            return found;
        }

        // Icône ajoutée avec un GUID puis désignée par sa fenêtre (ou l'inverse).
        foreach (var icon in _icons.Values)
        {
            if ((guid is not null && icon.Guid == guid) || (hwnd != IntPtr.Zero && icon.OwnerWindow == hwnd && icon.Id == id))
            {
                return icon;
            }
        }

        return null;
    }

    private static string KeyOf(IntPtr hwnd, uint id, Guid? guid) =>
        guid is { } g ? "g:" + g.ToString("N") : $"h:{hwnd.ToInt64():X}:{id}";

    private static bool ReadHidden(IntPtr p, uint flags, bool current)
    {
        if ((flags & NIF_STATE) == 0)
        {
            return current;
        }

        var state = (uint)Marshal.ReadInt32(p, OffsetState);
        var mask = (uint)Marshal.ReadInt32(p, OffsetStateMask);
        return (mask & NIS_HIDDEN) != 0 ? (state & NIS_HIDDEN) != 0 : current;
    }

    private static string ReadString(IntPtr p, int maxChars)
    {
        var s = Marshal.PtrToStringUni(p, maxChars);
        var end = s.IndexOf('\0');
        return (end >= 0 ? s[..end] : s).Trim();
    }

    private string? ProcessPath(uint pid)
    {
        if (pid == 0)
        {
            return null;
        }

        lock (_lock)
        {
            if (_processPaths.TryGetValue(pid, out var cached))
            {
                return cached;
            }
        }

        var path = Kernel32.GetProcessImagePath(pid);
        lock (_lock)
        {
            _processPaths[pid] = path;
        }

        return path;
    }

    /// <summary>Transmet un message à la barre des tâches de l'Explorateur, et renvoie sa réponse.</summary>
    private IntPtr Forward(uint msg, IntPtr wParam, IntPtr lParam)
    {
        var target = ExplorerTray();
        if (target == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var how = Native.InSendMessageEx(IntPtr.Zero);
        if ((how & (ISMEX_SEND | ISMEX_CALLBACK)) != 0)
        {
            Native.SendMessageTimeout(target, msg, wParam, lParam, Win32.SMTO_ABORTIFHUNG, 3000, out var result);
            return result;
        }

        if ((how & ISMEX_NOTIFY) != 0)
        {
            Native.SendNotifyMessage(target, msg, wParam, lParam);
        }
        else
        {
            User32.PostMessage(target, msg, wParam, lParam);
        }

        return IntPtr.Zero;
    }

    private IntPtr ExplorerTray()
    {
        if (_explorerTray == IntPtr.Zero || !User32.IsWindow(_explorerTray))
        {
            _explorerTray = WindowsTaskbar.Primary;
        }

        return _explorerTray;
    }

    private void OnTimer()
    {
        // Icônes d'applications fermées sans les retirer (plantage…).
        List<TrayIconData> dead;
        lock (_lock)
        {
            dead = _icons.Values.Where(i => i.OwnerWindow == IntPtr.Zero || !User32.IsWindow(i.OwnerWindow)).ToList();
            foreach (var d in dead)
            {
                _icons.Remove(d.Key);
            }

            if (_processPaths.Count > 256)
            {
                _processPaths.Clear();
            }
        }

        foreach (var d in dead)
        {
            IconRemoved?.Invoke(d.Key);
        }

        EnsureFirst();
        if (DateTime.UtcNow >= _rebroadcastAt)
        {
            _rebroadcastAt = DateTime.MaxValue;
            BroadcastTaskbarCreated();
        }
    }

    /// <summary>Garde notre fenêtre devant celle de l'Explorateur : c'est la première que trouvent les applications.</summary>
    private void EnsureFirst()
    {
        if (_window is not { IsAlive: true } w)
        {
            return;
        }

        if (User32.FindWindow(TrayClassName, null) == w.Handle)
        {
            _notFirstLogged = false;
            return;
        }

        User32.SetWindowPos(w.Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        if (!_notFirstLogged)
        {
            _notFirstLogged = true;
            Log.Debug("[notification] la barre de l'Explorateur était devant la nôtre : ordre rétabli");
        }
    }

    private void ApplyBounds()
    {
        if (_window is not { IsAlive: true } w)
        {
            return;
        }

        var r = _bounds;
        User32.SetWindowPos(w.Handle, Win32.HWND_TOPMOST, r.Left, r.Top, Math.Max(0, r.Width), Math.Max(0, r.Height),
            Win32.SWP_NOACTIVATE);
    }

    private void OnForeignTaskbarCreated()
    {
        // L'Explorateur a redémarré (nouvelle barre) : les applications se sont peut-être inscrites auprès de lui
        // avant que notre fenêtre repasse devant. On les invite de nouveau, une fois l'Explorateur prêt.
        // (Seulement si sa barre a changé : pas d'échange sans fin avec un autre programme qui diffuserait ce message.)
        var previous = _explorerTray;
        _explorerTray = WindowsTaskbar.Primary;
        EnsureFirst();
        if (_explorerTray != previous && _explorerTray != IntPtr.Zero)
        {
            Log.Info("[notification] Explorateur redémarré : nouvelle invitation des applications dans 3 s");
            _rebroadcastAt = DateTime.UtcNow.AddSeconds(3);
        }
    }

    /// <summary>Envoie « TaskbarCreated » aux fenêtres des autres processus : elles inscrivent de nouveau leurs icônes.</summary>
    private static void BroadcastTaskbarCreated()
    {
        var own = (uint)Environment.ProcessId;
        var count = 0;
        User32.EnumWindows((h, _) =>
        {
            User32.GetWindowThreadProcessId(h, out var pid);
            if (pid != own && Native.SendNotifyMessage(h, MessageWindow.WM_TASKBARCREATED, IntPtr.Zero, IntPtr.Zero))
            {
                count++;
            }

            return true;
        }, IntPtr.Zero);
        Log.Info($"[notification] applications invitées à inscrire leurs icônes ({count} fenêtre(s))");
    }

    // ------------------------------------------------------------------ Fenêtre et déclarations

    private sealed class TrayWindow : NativeWindow
    {
        private readonly NotificationAreaHost _host;

        public TrayWindow(NotificationAreaHost host)
        {
            _host = host;
            CreateHandle(TrayClassName, null, Win32.WS_POPUP, Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST, 0, 0, 0, 0, IntPtr.Zero);
        }

        protected override IntPtr WndProc(uint msg, IntPtr wParam, IntPtr lParam) =>
            _host.HandleMessage(this, msg, wParam, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    private static class Native
    {
        [DllImport("user32.dll")]
        public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        public static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        public static extern void PostQuitMessage(int nExitCode);

        [DllImport("user32.dll")]
        public static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool KillTimer(IntPtr hWnd, UIntPtr uIDEvent);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SendNotifyMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint InSendMessageEx(IntPtr lpReserved);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);
    }
}
