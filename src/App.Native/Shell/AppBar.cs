using System.Runtime.InteropServices;
using Haayaa.Core;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Shell;

/// <summary>
/// Barre d'application (SHAppBarMessage) : réserve une bande sur un bord de l'écran, comme la barre des tâches,
/// pour que les fenêtres agrandies ne recouvrent pas le dock. La bande est rendue au système par <see cref="Remove"/>.
/// </summary>
public sealed class AppBar : IDisposable
{
    /// <summary>Message de rappel envoyé par le shell à la fenêtre (wParam = notification ABN_*).</summary>
    public static readonly uint CallbackMessage = User32.RegisterWindowMessage(AppInfo.Name + ".AppBar");

    private readonly IntPtr _hwnd;

    public AppBar(IntPtr hwnd)
    {
        _hwnd = hwnd;
    }

    public bool IsRegistered { get; private set; }

    /// <summary>Bande actuellement réservée (pixels physiques).</summary>
    public RECT Reserved { get; private set; }

    /// <summary>
    /// Réserve une bande de <paramref name="thickness"/> pixels sur le bord <paramref name="edge"/> (ABE_*) du moniteur
    /// <paramref name="monitor"/>. Le shell peut la décaler (par exemple au-dessus de la barre des tâches) : la bande obtenue est renvoyée.
    /// </summary>
    public RECT Reserve(uint edge, RECT monitor, int thickness)
    {
        if (!IsRegistered)
        {
            var reg = New();
            reg.uCallbackMessage = CallbackMessage;
            IsRegistered = Shell32.SHAppBarMessage(Shell32.ABM_NEW, ref reg) != UIntPtr.Zero;
        }

        var abd = New();
        abd.uEdge = edge;
        abd.rc = Strip(edge, monitor, thickness);
        Shell32.SHAppBarMessage(Shell32.ABM_QUERYPOS, ref abd);
        abd.rc = Strip(edge, abd.rc, thickness);
        Shell32.SHAppBarMessage(Shell32.ABM_SETPOS, ref abd);
        Reserved = abd.rc;
        return abd.rc;
    }

    /// <summary>Rend la bande au système.</summary>
    public void Remove()
    {
        if (!IsRegistered)
        {
            return;
        }

        var abd = New();
        Shell32.SHAppBarMessage(Shell32.ABM_REMOVE, ref abd);
        IsRegistered = false;
        Reserved = default;
    }

    /// <summary>À appeler quand la fenêtre est activée ou déplacée (recommandation du shell).</summary>
    public void NotifyActivated()
    {
        if (IsRegistered)
        {
            var abd = New();
            Shell32.SHAppBarMessage(Shell32.ABM_ACTIVATE, ref abd);
        }
    }

    public void NotifyWindowPosChanged()
    {
        if (IsRegistered)
        {
            var abd = New();
            Shell32.SHAppBarMessage(Shell32.ABM_WINDOWPOSCHANGED, ref abd);
        }
    }

    public void Dispose() => Remove();

    private APPBARDATA New() => new() { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = _hwnd };

    /// <summary>Bande d'épaisseur donnée collée au bord <paramref name="edge"/> du rectangle.</summary>
    public static RECT Strip(uint edge, RECT r, int thickness) => edge switch
    {
        Shell32.ABE_LEFT => new RECT(r.Left, r.Top, r.Left + thickness, r.Bottom),
        Shell32.ABE_RIGHT => new RECT(r.Right - thickness, r.Top, r.Right, r.Bottom),
        Shell32.ABE_TOP => new RECT(r.Left, r.Top, r.Right, r.Top + thickness),
        _ => new RECT(r.Left, r.Bottom - thickness, r.Right, r.Bottom),
    };
}
