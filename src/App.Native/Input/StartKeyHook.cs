using System.Runtime.InteropServices;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Input;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Input;

/// <summary>
/// Crochet clavier bas niveau (WH_KEYBOARD_LL) qui remplace le menu Démarrer de Windows par le lanceur de Haayaa
/// (touche Windows seule, Ctrl+Échap) ; la décision est prise par <see cref="StartKeyTracker"/>.
/// <list type="bullet">
/// <item>Fil dédié avec sa propre boucle de messages : Windows retire sans prévenir un crochet qui tarde à répondre,
/// ce que le fil de l'interface (rendu, chargements) ne peut pas garantir.</item>
/// <item>Si l'interface ne répond plus (<see cref="ReportUiAlive"/> non appelé depuis quelques secondes), le crochet
/// laisse tout passer : la touche Windows rouvre alors le menu Démarrer de Windows au lieu de ne plus rien faire.</item>
/// <item>Les crochets sont appelés du plus récent au plus ancien : un jeu qui désactive la touche Windows avec son propre
/// crochet (installé après Haayaa) la retient avant nous. Le crochet n'est donc jamais réinstallé en cours de route.</item>
/// <item>Quand la fenêtre active appartient à une application lancée en administrateur, Windows n'appelle pas le crochet
/// d'un processus non élevé : la touche Windows y ouvre le menu Démarrer habituel.</item>
/// </list>
/// Le crochet disparaît avec le processus : rien à rétablir en cas d'arrêt brutal.
/// </summary>
public sealed class StartKeyHook : IDisposable
{
    /// <summary>Marque (dwExtraInfo) des touches envoyées par Haayaa, que le crochet laisse passer sans les compter.</summary>
    public static readonly IntPtr InjectionSignature = new(0x48415941); // « HAYA »

    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const uint WM_QUIT = 0x0012;
    private const uint PM_NOREMOVE = 0x0000;
    private const uint LLKHF_EXTENDED = 0x01;
    private const long UiTimeoutMs = 4000;

    private readonly StartKeyTracker _tracker = new();
    private readonly ManualResetEventSlim _ready = new();
    private readonly HookProc _proc; // référencé tant que le crochet existe (appelé par Windows)
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook;
    private long _uiAlive = Environment.TickCount64;
    private volatile bool _disposed;

    public StartKeyHook()
    {
        _proc = OnHook;
    }

    /// <summary>Touche Windows seule ou Ctrl+Échap. Déclenché sur le fil du crochet : à relayer vers l'interface, sans attendre.</summary>
    public event Action? StartRequested;

    public bool IsActive => _hook != IntPtr.Zero;

    /// <summary>Installe le crochet. Renvoie faux en cas d'échec (la touche Windows garde alors son effet habituel).</summary>
    public bool Start()
    {
        if (_thread is not null)
        {
            return IsActive;
        }

        _thread = new Thread(Run) { IsBackground = true, Name = "Haayaa.StartKey", Priority = ThreadPriority.Highest };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(3));
        return IsActive;
    }

    /// <summary>À appeler régulièrement depuis le fil de l'interface (toutes les secondes environ).</summary>
    public void ReportUiAlive() => Interlocked.Exchange(ref _uiAlive, Environment.TickCount64);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_thread is null)
        {
            return;
        }

        if (_threadId != 0)
        {
            PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }

        if (Thread.CurrentThread != _thread)
        {
            _thread.Join(TimeSpan.FromSeconds(2));
        }
    }

    private void Run()
    {
        _threadId = Kernel32.GetCurrentThreadId();
        PeekMessage(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE); // file de messages créée avant toute demande d'arrêt
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Kernel32.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            Log.Warn($"[clavier] crochet de la touche Windows impossible (erreur {Marshal.GetLastWin32Error()}) : menu Démarrer de Windows conservé");
            _ready.Set();
            return;
        }

        Log.Info("[clavier] touche Windows et Ctrl+Échap : ouverture du lanceur");
        _ready.Set();

        // Aucune fenêtre : la boucle sert à recevoir les appels du crochet, jusqu'à WM_QUIT.
        while (!_disposed && GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }

        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        Log.Info("[clavier] touche Windows rendue au menu Démarrer de Windows");
    }

    private IntPtr OnHook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && !_disposed)
        {
            try
            {
                var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if (data.dwExtraInfo != InjectionSignature)
                {
                    if (Environment.TickCount64 - Interlocked.Read(ref _uiAlive) > UiTimeoutMs)
                    {
                        // Interface figée : comportement de Windows (le lanceur ne pourrait pas s'ouvrir).
                        _tracker.Reset();
                    }
                    else
                    {
                        var vk = (int)data.vkCode;
                        var down = (int)wParam is WM_KEYDOWN or WM_SYSKEYDOWN;

                        // Dans un crochet bas niveau, l'état asynchrone d'une touche n'est mis à jour qu'après l'appel :
                        // il indique donc si elle était déjà enfoncée (répétition automatique).
                        var decision = _tracker.OnKey(vk, down, IsDown(vk), HeldModifiers());
                        if (decision.ReplayMaskedRelease && !SendMaskedRelease(data))
                        {
                            // Envoi refusé : le relâchement suit son cours (le menu de Windows s'ouvrira lui aussi,
                            // mais la touche Windows ne reste jamais enfoncée pour le système).
                            decision = decision with { Swallow = false };
                        }

                        if (decision.OpenLauncher)
                        {
                            StartRequested?.Invoke();
                        }

                        if (decision.Swallow)
                        {
                            return new IntPtr(1);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Jamais d'exception dans un crochet : la touche suit son cours normal.
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static bool IsDown(int vk) => (User32.GetAsyncKeyState(vk) & 0x8000) != 0;

    private static HotKeyModifiers HeldModifiers()
    {
        var held = HotKeyModifiers.None;
        if (IsDown(Win32.VK_CONTROL))
        {
            held |= HotKeyModifiers.Control;
        }

        if (IsDown(Win32.VK_SHIFT))
        {
            held |= HotKeyModifiers.Shift;
        }

        if (IsDown(Win32.VK_MENU))
        {
            held |= HotKeyModifiers.Alt;
        }

        return held;
    }

    /// <summary>
    /// Rejoue le relâchement retenu de la touche Windows derrière une touche neutre (appui, relâchement), le tout marqué
    /// comme envoyé par Haayaa. L'ordre vu par Windows est le bon que les touches envoyées depuis le crochet soient traitées
    /// aussitôt ou après l'événement en cours, puisque le vrai relâchement est retenu. Renvoie faux si l'envoi est refusé.
    /// </summary>
    private static bool SendMaskedRelease(in KBDLLHOOKSTRUCT winKey)
    {
        var extended = (winKey.flags & LLKHF_EXTENDED) != 0 ? Win32.KEYEVENTF_EXTENDEDKEY : 0;
        var inputs = new[]
        {
            Key(StartKeyTracker.VkMask, 0, 0),
            Key(StartKeyTracker.VkMask, 0, Win32.KEYEVENTF_KEYUP),
            Key((int)winKey.vkCode, (ushort)winKey.scanCode, Win32.KEYEVENTF_KEYUP | extended),
        };
        return User32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
    }

    private static INPUT Key(int vk, ushort scan, uint flags) => new()
    {
        type = Win32.INPUT_KEYBOARD,
        u = new INPUTUNION { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = scan, dwFlags = flags, dwExtraInfo = InjectionSignature } },
    };

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);
}
