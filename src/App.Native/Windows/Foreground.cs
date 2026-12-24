using Haayaa.Native.Interop;
using Haayaa.Native.Taskbar;

namespace Haayaa.Native.Windows;

/// <summary>Premier plan : le donner à une fenêtre de l'application, le rendre, savoir qui l'a.</summary>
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

    /// <summary>
    /// Rend le premier plan à la fenêtre qui l'avait, tant que l'application l'a encore. Fermée ou réduite entre-temps,
    /// cette fenêtre laisse la place à la première fenêtre d'application affichée, sinon au bureau.
    /// </summary>
    public static void GiveBack(IntPtr hwnd)
    {
        if (!User32.IsWindowVisible(hwnd) || User32.IsIconic(hwnd) || TaskbarWindows.IsCloaked(hwnd))
        {
            hwnd = TaskbarWindows.Enumerate().FirstOrDefault(h => !User32.IsIconic(h), User32.GetShellWindow());
        }

        User32.SetForegroundWindow(hwnd);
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
