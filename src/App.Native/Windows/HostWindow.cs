using System.Runtime.InteropServices;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Windows;

/// <summary>
/// Fenêtre enfant « conteneur » sans contenu propre.
/// Elle est créée avec WS_EX_NOREDIRECTIONBITMAP : elle n'a pas de surface de rendu,
/// donc les zones non couvertes par ses enfants (WebView2 à fond transparent) laissent voir le fond d'écran.
/// Utilisée pour l'hôte par moniteur et pour l'hôte de chaque widget.
/// </summary>
public sealed class HostWindow : NativeWindow
{
    public const string ClassName = "Haayaa.HostWindow";

    private IntPtr _region;

    /// <summary>Crée une fenêtre enfant de <paramref name="parent"/> à la position indiquée (coordonnées client du parent).</summary>
    public HostWindow(IntPtr parent, int x, int y, int width, int height, string title, bool visible = true)
    {
        Title = title;
        uint style = Win32.WS_CHILD | Win32.WS_CLIPCHILDREN | Win32.WS_CLIPSIBLINGS | (visible ? Win32.WS_VISIBLE : 0);
        uint exStyle = Win32.WS_EX_NOPARENTNOTIFY | Win32.WS_EX_NOREDIRECTIONBITMAP;
        CreateHandle(ClassName, title, style, exStyle, x, y, Math.Max(1, width), Math.Max(1, height), parent);
    }

    public string Title { get; }

    /// <summary>Résultat renvoyé pour WM_MOUSEACTIVATE (MA_ACTIVATE par défaut).</summary>
    public int MouseActivateResult { get; set; } = Win32.MA_ACTIVATE;

    /// <summary>Nouvelle taille client (pixels physiques).</summary>
    public event Action<int, int>? Resized;

    /// <summary>La fenêtre a reçu le focus clavier.</summary>
    public event Action? FocusReceived;

    /// <summary>Crochet optionnel : renvoie une valeur pour court-circuiter le traitement par défaut.</summary>
    public Func<uint, IntPtr, IntPtr, IntPtr?>? MessageHook { get; set; }

    /// <summary>Positionne la fenêtre (coordonnées client du parent, pixels physiques).</summary>
    public void SetBounds(int x, int y, int width, int height)
    {
        if (Handle == IntPtr.Zero)
        {
            return;
        }

        User32.SetWindowPos(Handle, IntPtr.Zero, x, y, Math.Max(1, width), Math.Max(1, height),
            Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
    }

    /// <summary>Rectangle courant en coordonnées client du parent.</summary>
    public RECT GetBoundsInParent()
    {
        if (Handle == IntPtr.Zero || !User32.GetWindowRect(Handle, out var r))
        {
            return default;
        }

        var parent = User32.GetParent(Handle);
        if (parent != IntPtr.Zero)
        {
            var p = new POINT(r.Left, r.Top);
            User32.ScreenToClient(parent, ref p);
            return RECT.FromXYWH(p.X, p.Y, r.Width, r.Height);
        }

        return r;
    }

    /// <summary>Taille de la zone client (pixels physiques).</summary>
    public (int Width, int Height) GetClientSize()
    {
        if (Handle == IntPtr.Zero || !User32.GetClientRect(Handle, out var r))
        {
            return (0, 0);
        }

        return (r.Width, r.Height);
    }

    public void Show(bool visible)
    {
        if (Handle != IntPtr.Zero)
        {
            User32.ShowWindow(Handle, visible ? Win32.SW_SHOWNA : Win32.SW_HIDE);
        }
    }

    /// <summary>Change le parent de la fenêtre (le style WS_CHILD est conservé).</summary>
    public bool Reparent(IntPtr newParent)
    {
        if (Handle == IntPtr.Zero)
        {
            return false;
        }

        if (User32.GetParent(Handle) == newParent)
        {
            return true;
        }

        Marshal.SetLastPInvokeError(0);
        var previous = User32.SetParent(Handle, newParent);
        var err = Marshal.GetLastPInvokeError();
        if (previous == IntPtr.Zero && err != 0)
        {
            Log.Warn($"SetParent({Title}) a échoué : erreur Win32 {err}");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Définit la région de la fenêtre (zones cliquables et visibles) comme l'union de rectangles,
    /// en coordonnées client. <c>null</c> supprime la région (fenêtre entière).
    /// </summary>
    public void SetRegion(IReadOnlyCollection<RECT>? rects)
    {
        if (Handle == IntPtr.Zero)
        {
            return;
        }

        if (rects is null)
        {
            if (_region != IntPtr.Zero)
            {
                User32.SetWindowRgn(Handle, IntPtr.Zero, true);
                _region = IntPtr.Zero;
            }

            return;
        }

        var region = Gdi32.CreateRectRgn(0, 0, 0, 0);
        foreach (var r in rects)
        {
            var part = Gdi32.CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom);
            Gdi32.CombineRgn(region, region, part, Win32.RGN_OR);
            Gdi32.DeleteObject(part);
        }

        // Le système devient propriétaire de la région : on ne la libère pas nous-mêmes.
        if (User32.SetWindowRgn(Handle, region, true) == 0)
        {
            Gdi32.DeleteObject(region);
            return;
        }

        _region = region;
    }

    protected override IntPtr WndProc(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (MessageHook is not null)
        {
            var hooked = MessageHook(msg, wParam, lParam);
            if (hooked.HasValue)
            {
                return hooked.Value;
            }
        }

        switch (msg)
        {
            case Win32.WM_ERASEBKGND:
                return new IntPtr(1);

            case Win32.WM_PAINT:
                User32.ValidateRect(Handle, IntPtr.Zero);
                return IntPtr.Zero;

            case Win32.WM_SIZE:
                Resized?.Invoke(Win32.LoWordU(lParam), (int)(((long)lParam >> 16) & 0xFFFF));
                return IntPtr.Zero;

            case Win32.WM_SETFOCUS:
                FocusReceived?.Invoke();
                return IntPtr.Zero;

            case Win32.WM_MOUSEACTIVATE:
                return new IntPtr(MouseActivateResult);

            case Win32.WM_NCHITTEST:
                return new IntPtr(Win32.HTCLIENT);
        }

        return base.WndProc(msg, wParam, lParam);
    }
}
