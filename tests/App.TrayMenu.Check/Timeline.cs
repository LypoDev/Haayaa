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
    private IntPtr _watched;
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
    /// Autre programme passé au premier plan pendant que le menu surveillé était ouvert (une fenêtre s'ouvre parfois toute
    /// seule sur une machine neuve). Ce qui passe au premier plan après la fermeture du menu ne compte pas.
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

    /// <summary>Surveille ce menu jusqu'à sa fermeture.</summary>
    public void Watch(IntPtr menu)
    {
        lock (_lines)
        {
            _watched = menu;
        }
    }

    public void Note(string text)
    {
        lock (_lines)
        {
            _lines.Add($"  {_clock.Elapsed.TotalMilliseconds,7:F0} ms  {text}");
        }
    }

    public void Restart()
    {
        lock (_lines)
        {
            _lines.Clear();
            _clock.Restart();
            _watched = IntPtr.Zero;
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
                    if (_watched != IntPtr.Zero && IsOtherProgram(hwnd))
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
                    if (hwnd == _watched)
                    {
                        _watched = IntPtr.Zero;
                    }
                }

                break;
        }
    }

    /// <summary>Ni Haayaa, ni l'Explorateur, ni l'essai lui-même.</summary>
    private bool IsOtherProgram(IntPtr hwnd)
    {
        var pid = Native.PidOf(hwnd);
        return pid != _pid && pid != Environment.ProcessId && pid != Native.PidOf(Native.FindWindow("Shell_TrayWnd", null));
    }
}
