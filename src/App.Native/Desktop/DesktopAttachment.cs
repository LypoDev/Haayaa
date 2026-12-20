using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;
using Haayaa.Native.Windows;

namespace Haayaa.Native.Desktop;

/// <summary>
/// Accroche des fenêtres hôtes au bureau (SetParent vers le WorkerW ou vers l'hôte des icônes)
/// et gère leur ordre Z par rapport aux icônes.
/// </summary>
public sealed class DesktopAttachment
{
    /// <summary>Fenêtres du bureau actuellement utilisées (null si non localisées).</summary>
    public DesktopWindows? Windows { get; private set; }

    /// <summary>(Re)localise les fenêtres du bureau. Journalise le cas détecté.</summary>
    public bool Refresh(TimeSpan timeout)
    {
        var located = DesktopLocator.Locate(timeout);
        Windows = located;
        if (located is null)
        {
            Log.Error("[bureau] impossible de localiser le bureau (Progman/WorkerW)");
            return false;
        }

        Log.Info("[bureau] " + located.Describe());
        return true;
    }

    /// <summary>Vrai si les fenêtres du bureau sont toujours valides.</summary>
    public bool IsValid => Windows?.IsValid == true;

    /// <summary>Fenêtre parente à utiliser pour une couche donnée.</summary>
    public IntPtr GetParentFor(DesktopLayer layer)
    {
        var w = Windows;
        if (w is null)
        {
            return IntPtr.Zero;
        }

        return layer == DesktopLayer.AboveIcons ? w.IconHost : w.WallpaperHost;
    }

    /// <summary>
    /// Place une fenêtre hôte dans la couche demandée et à la position écran indiquée (pixels physiques).
    /// </summary>
    public bool Place(HostWindow host, DesktopLayer layer, RECT screenRect)
    {
        var w = Windows;
        if (w is null || host.Handle == IntPtr.Zero)
        {
            return false;
        }

        var parent = GetParentFor(layer);
        if (!host.Reparent(parent))
        {
            return false;
        }

        // Ordre Z parmi les enfants du parent :
        //  - au-dessus des icônes : premier enfant de l'hôte des icônes (devant SHELLDLL_DefView) ;
        //  - derrière les icônes : seul enfant du WorkerW, ou juste derrière SHELLDLL_DefView en mode repli.
        IntPtr insertAfter = layer == DesktopLayer.BehindIcons && w.Structure == DesktopStructure.ProgmanOnly
            ? w.DefView
            : Win32.HWND_TOP;

        var origin = new POINT(screenRect.Left, screenRect.Top);
        User32.ScreenToClient(parent, ref origin);

        var ok = User32.SetWindowPos(host.Handle, insertAfter, origin.X, origin.Y, screenRect.Width, screenRect.Height,
            Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW | Win32.SWP_NOOWNERZORDER);
        if (!ok)
        {
            Log.Warn($"[bureau] SetWindowPos({host.Title}) a échoué : {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}");
        }

        return ok;
    }

    /// <summary>Vérifie que la fenêtre est dans le bon parent et au bon rang ; corrige si besoin. Renvoie true si une correction a eu lieu.</summary>
    public bool EnsurePlacement(HostWindow host, DesktopLayer layer, RECT screenRect)
    {
        var w = Windows;
        if (w is null || host.Handle == IntPtr.Zero)
        {
            return false;
        }

        var parent = GetParentFor(layer);
        var needsFix = User32.GetParent(host.Handle) != parent;

        if (!needsFix && layer == DesktopLayer.AboveIcons)
        {
            // Doit rester devant SHELLDLL_DefView.
            needsFix = !IsAbove(host.Handle, w.DefView);
        }
        else if (!needsFix && w.Structure == DesktopStructure.ProgmanOnly)
        {
            needsFix = !IsAbove(w.DefView, host.Handle);
        }

        if (!needsFix && User32.GetWindowRect(host.Handle, out var current) && !current.Equals(screenRect))
        {
            needsFix = true;
        }

        if (needsFix)
        {
            Place(host, layer, screenRect);
        }

        return needsFix;
    }

    /// <summary>Vrai si <paramref name="a"/> est devant <paramref name="b"/> parmi des fenêtres sœurs.</summary>
    private static bool IsAbove(IntPtr a, IntPtr b)
    {
        if (User32.GetParent(a) != User32.GetParent(b))
        {
            return true;
        }

        for (var h = User32.GetWindow(a, Win32.GW_HWNDNEXT); h != IntPtr.Zero; h = User32.GetWindow(h, Win32.GW_HWNDNEXT))
        {
            if (h == b)
            {
                return true;
            }
        }

        return false;
    }
}
