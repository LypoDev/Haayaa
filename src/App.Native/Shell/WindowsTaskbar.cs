using System.Runtime.InteropServices;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Shell;

/// <summary>
/// Barre des tâches de Windows : masquage (option « remplacer la barre des tâches »),
/// état « masquer automatiquement » et ouverture du menu Démarrer.
/// </summary>
public static class WindowsTaskbar
{
    /// <summary>Barre principale (Shell_TrayWnd) de l'Explorateur, ou zéro si l'Explorateur ne tourne pas.</summary>
    public static IntPtr Primary
    {
        get
        {
            // La zone de notification du dock (NotificationAreaHost) porte aussi la classe Shell_TrayWnd :
            // on ignore les fenêtres de notre propre processus.
            var own = (uint)Environment.ProcessId;
            var h = IntPtr.Zero;
            while ((h = User32.FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null)) != IntPtr.Zero)
            {
                User32.GetWindowThreadProcessId(h, out var pid);
                if (pid != own)
                {
                    return h;
                }
            }

            return IntPtr.Zero;
        }
    }

    /// <summary>
    /// Vrai si le volet « icônes cachées » de la barre des tâches de Windows est ouvert (Windows 11 : fenêtre créée à
    /// l'ouverture du volet ; Windows 10 : fenêtre permanente, masquée quand le volet est fermé).
    /// </summary>
    public static bool IsOverflowOpen()
    {
        foreach (var cls in new[] { "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow" })
        {
            var h = User32.FindWindow(cls, null);
            if (h != IntPtr.Zero && User32.IsWindowVisible(h) &&
                !(Dwmapi.DwmGetWindowAttribute(h, Dwmapi.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Barre principale et barres des écrans secondaires.</summary>
    public static List<IntPtr> GetAll()
    {
        var list = new List<IntPtr>();
        var primary = Primary;
        if (primary != IntPtr.Zero)
        {
            list.Add(primary);
        }

        User32.EnumWindows((h, _) =>
        {
            if (User32.GetClassNameOf(h) == "Shell_SecondaryTrayWnd")
            {
                list.Add(h);
            }

            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Vrai si l'option « masquer automatiquement la barre des tâches » est active.</summary>
    public static bool IsAutoHide()
    {
        var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = Primary };
        return ((long)(ulong)Shell32.SHAppBarMessage(Shell32.ABM_GETSTATE, ref abd) & Shell32.ABS_AUTOHIDE) != 0;
    }

    /// <summary>Active ou désactive le masquage automatique (libère ou réserve l'espace de la barre des tâches).</summary>
    public static void SetAutoHide(bool autoHide)
    {
        var abd = new APPBARDATA
        {
            cbSize = Marshal.SizeOf<APPBARDATA>(),
            hWnd = Primary,
            lParam = new IntPtr((autoHide ? Shell32.ABS_AUTOHIDE : 0) | Shell32.ABS_ALWAYSONTOP),
        };
        Shell32.SHAppBarMessage(Shell32.ABM_SETSTATE, ref abd);
    }

    /// <summary>Vrai si au moins une barre des tâches est visible.</summary>
    public static bool IsAnyVisible() => GetAll().Any(User32.IsWindowVisible);

    /// <summary>Affiche ou masque toutes les barres des tâches.</summary>
    public static void SetVisible(bool visible)
    {
        foreach (var h in GetAll())
        {
            User32.ShowWindow(h, visible ? Win32.SW_SHOWNA : Win32.SW_HIDE);
        }
    }

    /// <summary>Ouvre le menu Démarrer (comme un clic sur le bouton Démarrer).</summary>
    public static void OpenStartMenu()
    {
        var tray = Primary;
        if (tray != IntPtr.Zero && User32.PostMessage(tray, Win32.WM_SYSCOMMAND, new IntPtr(Win32.SC_TASKLIST), IntPtr.Zero))
        {
            return;
        }

        // Repli : touche Windows, marquée pour que le crochet de Haayaa (lanceur) la laisse au menu Démarrer de Windows.
        Log.Debug("[dock] menu Démarrer via la touche Windows");
        var mark = Input.StartKeyHook.InjectionSignature;
        var inputs = new[]
        {
            new INPUT { type = Win32.INPUT_KEYBOARD, u = new INPUTUNION { ki = new KEYBDINPUT { wVk = Win32.VK_LWIN, dwExtraInfo = mark } } },
            new INPUT { type = Win32.INPUT_KEYBOARD, u = new INPUTUNION { ki = new KEYBDINPUT { wVk = Win32.VK_LWIN, dwFlags = Win32.KEYEVENTF_KEYUP, dwExtraInfo = mark } } },
        };
        User32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }
}
