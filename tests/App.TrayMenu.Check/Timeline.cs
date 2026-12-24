using System.Diagnostics;
using System.Windows.Forms;

namespace Haayaa.TrayMenuCheck;

/// <summary>
/// Chronologie d'un essai, à lire quand il échoue : changements de premier plan, fenêtres de Haayaa affichées ou
/// masquées (événements de Windows) et étapes de l'essai.
/// </summary>
internal sealed class Timeline : IDisposable
{
    private readonly List<string> _lines = [];
    private readonly Native.WinEventProc _proc;
    private readonly Thread _thread;
    private readonly int _pid;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private ApplicationContext? _loop;
    private bool _watching;
    private IntPtr _menu;
    private string? _intruder;

    public Timeline(int pid)
    {
        _pid = pid;
        _proc = OnEvent;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            // Les événements arrivent par la boucle de messages du fil qui les demande.
            var foreground = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, 0);
            var windows = Native.SetWinEventHook(Native.EVENT_OBJECT_SHOW, Native.EVENT_OBJECT_HIDE, IntPtr.Zero, _proc, (uint)_pid, 0, 0);
            _loop = new ApplicationContext();
            ready.Set();
            Application.Run(_loop);
            Native.UnhookWinEvent(foreground);
            Native.UnhookWinEvent(windows);
        }) { IsBackground = true };
        _thread.Start();
        ready.Wait();
    }

    /// <summary>
    /// Autre programme passé au premier plan pendant l'essai (une fenêtre s'ouvre parfois toute seule sur une machine
    /// neuve). Quand le menu s'est refermé tout seul, ce qui passe au premier plan ensuite ne compte pas.
    /// </summary>
    public string? Intruder
    {
        get
        {
            lock (_lines)
            {
                return _intruder;
            }
        }
    }

    /// <summary>Menu ouvert : s'il se ferme tout seul, la surveillance du premier plan s'arrête.</summary>
    public void MenuOpened(IntPtr menu)
    {
        lock (_lines)
        {
            _menu = menu;
        }

        Note("menu ouvert");
    }

    /// <summary>L'essai va fermer le menu : la surveillance continue.</summary>
    public void MenuClosing()
    {
        lock (_lines)
        {
            _menu = IntPtr.Zero;
        }
    }

    public void Note(string text)
    {
        lock (_lines)
        {
            _lines.Add($"  {_clock.Elapsed.TotalMilliseconds,7:F0} ms  {text}");
        }
    }

    /// <summary>Nouvel essai : le premier plan est surveillé dès maintenant.</summary>
    public void Restart()
    {
        lock (_lines)
        {
            _lines.Clear();
            _clock.Restart();
            _watching = true;
            _menu = IntPtr.Zero;
            _intruder = null;
        }
    }

    public void Print()
    {
        lock (_lines)
        {
            _lines.ForEach(Console.WriteLine);
        }
    }

    public void Dispose()
    {
        _loop?.ExitThread();
        _thread.Join(2000);
    }

    private void OnEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd == IntPtr.Zero || idObject != 0)
        {
            return;
        }

        switch (evt)
        {
            case Native.EVENT_SYSTEM_FOREGROUND:
                Note($"premier plan : {Native.Describe(hwnd)}");
                lock (_lines)
                {
                    if (_watching && IsOtherProgram(hwnd))
                    {
                        _intruder ??= Native.Describe(hwnd);
                    }
                }

                break;
            case Native.EVENT_OBJECT_SHOW when Native.GetWindowRect(hwnd, out var r):
                Note($"affichée : {Native.Describe(hwnd)}, {r}");
                break;
            case Native.EVENT_OBJECT_HIDE:
                Note($"masquée : {Native.Describe(hwnd)}");
                lock (_lines)
                {
                    if (hwnd == _menu)
                    {
                        _watching = false;
                    }
                }

                break;
        }
    }

    /// <summary>Ni Haayaa, ni l'Explorateur, ni l'essai lui-même.</summary>
    private bool IsOtherProgram(IntPtr hwnd)
    {
        var pid = Native.PidOf(hwnd);
        return pid != _pid && pid != Environment.ProcessId && pid != Native.PidOf(Native.GetShellWindow());
    }
}
