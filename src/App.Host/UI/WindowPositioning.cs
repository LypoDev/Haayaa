using System.Windows;
using System.Windows.Interop;
using Haayaa.Native.Interop;
using Haayaa.Native.Monitors;

namespace Haayaa.Host.UI;

/// <summary>
/// Placement des fenêtres WPF en pixels physiques : indispensable avec des écrans d'échelles différentes
/// (Per-Monitor V2), où les coordonnées WPF dépendent de l'écran de départ de la fenêtre.
/// </summary>
public static class WindowPositioning
{
    public static IntPtr EnsureHandle(Window window) => new WindowInteropHelper(window).EnsureHandle();

    /// <summary>Rectangle de la fenêtre en pixels physiques.</summary>
    public static RECT GetPhysicalRect(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        return hwnd != IntPtr.Zero && User32.GetWindowRect(hwnd, out var r) ? r : default;
    }

    /// <summary>Déplace (et redimensionne si demandé) la fenêtre en pixels physiques.</summary>
    public static void SetPhysicalBounds(Window window, int x, int y, int? width = null, int? height = null)
    {
        var hwnd = EnsureHandle(window);
        var flags = Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE;
        if (width is null || height is null)
        {
            flags |= Win32.SWP_NOSIZE;
        }

        User32.SetWindowPos(hwnd, IntPtr.Zero, x, y, width ?? 0, height ?? 0, flags);
    }

    /// <summary>Centre horizontalement la fenêtre en haut de la zone de travail d'un écran.</summary>
    public static void PlaceTopCenter(Window window, DisplayMonitor monitor, double marginDip)
    {
        var r = GetPhysicalRect(window);
        var wa = monitor.WorkArea;
        var x = wa.Left + (wa.Width - r.Width) / 2;
        var y = wa.Top + (int)Math.Round(marginDip * monitor.Scale);
        SetPhysicalBounds(window, x, y);
    }

    /// <summary>Place la fenêtre contre le bord gauche de la zone de travail, sur toute sa hauteur (marges en DIP).</summary>
    public static void PlaceLeftPanel(Window window, DisplayMonitor monitor, double widthDip, double marginDip, double topMarginDip)
    {
        var s = monitor.Scale;
        var wa = monitor.WorkArea;
        var m = (int)Math.Round(marginDip * s);
        var top = (int)Math.Round(topMarginDip * s);
        SetPhysicalBounds(window, wa.Left + m, wa.Top + top, (int)Math.Round(widthDip * s), wa.Height - top - m);
    }

    /// <summary>Centre la fenêtre sur un écran.</summary>
    public static void CenterOn(Window window, DisplayMonitor monitor)
    {
        var r = GetPhysicalRect(window);
        var wa = monitor.WorkArea;
        SetPhysicalBounds(window, wa.Left + (wa.Width - r.Width) / 2, wa.Top + (wa.Height - r.Height) / 2);
    }
}
