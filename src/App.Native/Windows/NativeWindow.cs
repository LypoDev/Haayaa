using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Windows;

/// <summary>
/// Classe de base pour les fenêtres Win32 « brutes » créées par l'application (hors WPF).
/// Les messages sont distribués par la boucle de messages du thread qui crée la fenêtre
/// (le thread UI WPF dans l'application).
/// </summary>
public abstract class NativeWindow : IDisposable
{
    private static readonly User32.WndProc s_wndProc = StaticWndProc;
    private static readonly IntPtr s_wndProcPtr = Marshal.GetFunctionPointerForDelegate(s_wndProc);
    private static readonly ConcurrentDictionary<IntPtr, NativeWindow> s_windows = new();
    private static readonly HashSet<string> s_registeredClasses = new();
    private static readonly object s_classLock = new();

    [ThreadStatic]
    private static NativeWindow? t_creating;

    /// <summary>Handle de la fenêtre (IntPtr.Zero une fois détruite).</summary>
    public IntPtr Handle { get; private set; }

    /// <summary>Vrai si la fenêtre existe encore côté Windows.</summary>
    public bool IsAlive => Handle != IntPtr.Zero && User32.IsWindow(Handle);

    /// <summary>Vrai si la destruction a été demandée par l'application (et non subie, ex. redémarrage d'explorer.exe).</summary>
    public bool DestroyRequested { get; private set; }

    /// <summary>Déclenché après WM_NCDESTROY.</summary>
    public event EventHandler? Destroyed;

    protected static IntPtr HInstance { get; } = Kernel32.GetModuleHandle(null);

    /// <summary>Enregistre une classe de fenêtre (une seule fois par nom).</summary>
    protected static void EnsureClassRegistered(string className, uint style = Win32.CS_DBLCLKS)
    {
        lock (s_classLock)
        {
            if (s_registeredClasses.Contains(className))
            {
                return;
            }

            var wc = new WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<WNDCLASSEX>(),
                style = style,
                lpfnWndProc = s_wndProcPtr,
                hInstance = HInstance,
                hCursor = User32.LoadCursor(IntPtr.Zero, new IntPtr(Win32.IDC_ARROW)),
                hbrBackground = IntPtr.Zero,
                lpszClassName = className,
            };

            if (User32.RegisterClassEx(ref wc) == 0)
            {
                var err = Marshal.GetLastWin32Error();
                // 1410 = ERROR_CLASS_ALREADY_EXISTS : acceptable.
                if (err != 1410)
                {
                    throw new Win32Exception(err, $"RegisterClassEx({className}) a échoué");
                }
            }

            s_registeredClasses.Add(className);
        }
    }

    /// <summary>Crée la fenêtre Win32. Le handle est associé à l'instance dès WM_NCCREATE.</summary>
    protected void CreateHandle(string className, string? title, uint style, uint exStyle, int x, int y, int width, int height, IntPtr parent)
    {
        EnsureClassRegistered(className);
        t_creating = this;
        try
        {
            var hwnd = User32.CreateWindowEx(exStyle, className, title, style, x, y, width, height, parent, IntPtr.Zero, HInstance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"CreateWindowEx({className}) a échoué");
            }

            if (Handle == IntPtr.Zero)
            {
                Handle = hwnd;
                s_windows[hwnd] = this;
            }
        }
        finally
        {
            t_creating = null;
        }
    }

    /// <summary>Procédure de fenêtre de l'instance. Par défaut : DefWindowProc.</summary>
    protected virtual IntPtr WndProc(uint msg, IntPtr wParam, IntPtr lParam)
    {
        return User32.DefWindowProc(Handle, msg, wParam, lParam);
    }

    protected virtual void OnDestroyed()
    {
        Destroyed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Détruit la fenêtre (doit être appelé sur le thread propriétaire).</summary>
    public void Destroy()
    {
        if (Handle == IntPtr.Zero)
        {
            return;
        }

        DestroyRequested = true;
        if (User32.IsWindow(Handle))
        {
            User32.DestroyWindow(Handle);
        }
        else
        {
            s_windows.TryRemove(Handle, out _);
            Handle = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        Destroy();
        GC.SuppressFinalize(this);
    }

    private static IntPtr StaticWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (!s_windows.TryGetValue(hwnd, out var window))
        {
            window = t_creating;
            if (window is not null)
            {
                window.Handle = hwnd;
                s_windows[hwnd] = window;
            }
        }

        if (window is null)
        {
            return User32.DefWindowProc(hwnd, msg, wParam, lParam);
        }

        try
        {
            return window.WndProc(msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            // Une exception ne doit jamais traverser la frontière native (plantage garanti).
            Log.Error($"Exception dans WndProc (msg=0x{msg:X4}) de {window.GetType().Name}", ex);
            return User32.DefWindowProc(hwnd, msg, wParam, lParam);
        }
        finally
        {
            if (msg == Win32.WM_NCDESTROY)
            {
                s_windows.TryRemove(hwnd, out _);
                window.Handle = IntPtr.Zero;
                try
                {
                    window.OnDestroyed();
                }
                catch (Exception ex)
                {
                    Log.Error("Exception dans OnDestroyed", ex);
                }
            }
        }
    }
}
