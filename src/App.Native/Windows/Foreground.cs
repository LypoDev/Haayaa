using Haayaa.Native.Interop;

namespace Haayaa.Native.Windows;

/// <summary>Premier plan : le donner à une fenêtre de l'application, savoir qui l'a.</summary>
public static class Foreground
{
    /// <summary>
    /// Met la fenêtre au premier plan : directement quand Windows l'autorise (clic sur l'icône de notification), sinon
    /// en se rattachant un instant au fil d'entrée de la fenêtre au premier plan. Vrai si la fenêtre l'a obtenu.
    /// </summary>
    public static bool Take(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var foreground = User32.GetForegroundWindow();
        if (foreground == hwnd || User32.SetForegroundWindow(hwnd))
        {
            return true;
        }

        var current = Kernel32.GetCurrentThreadId();
        var other = foreground == IntPtr.Zero ? 0 : User32.GetWindowThreadProcessId(foreground, out _);
        var attached = other != 0 && other != current && User32.AttachThreadInput(current, other, true);
        try
        {
            User32.BringWindowToTop(hwnd);
            User32.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                User32.AttachThreadInput(current, other, false);
            }
        }

        return User32.GetForegroundWindow() == hwnd;
    }

    /// <summary>Vrai si la fenêtre au premier plan appartient à ce processus.</summary>
    public static bool IsOurs()
    {
        var foreground = User32.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        User32.GetWindowThreadProcessId(foreground, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    /// <summary>Fenêtre au premier plan, pour le journal : classe et exécutable.</summary>
    public static string Describe()
    {
        var foreground = User32.GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return "aucune";
        }

        User32.GetWindowThreadProcessId(foreground, out var pid);
        var exe = Path.GetFileName(Kernel32.GetProcessImagePath(pid) ?? "?");
        return $"{User32.GetClassNameOf(foreground)} ({exe}{(pid == (uint)Environment.ProcessId ? ", Haayaa" : string.Empty)})";
    }
}
