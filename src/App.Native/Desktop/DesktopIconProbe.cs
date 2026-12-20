using System.Runtime.InteropServices;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Desktop;

/// <summary>
/// Connaît la position des icônes du bureau (via l'accessibilité MSAA de la liste SysListView32),
/// pour ne pas masquer une icône posée sur un widget quand celui-ci passe au-dessus des icônes.
/// Les positions sont rafraîchies en arrière-plan, au plus toutes les 2 secondes et seulement si elles sont demandées.
/// </summary>
public sealed class DesktopIconProbe : IDisposable
{
    private const int STATE_SYSTEM_INVISIBLE = 0x8000;
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(2);

    private volatile RECT[] _icons = Array.Empty<RECT>();
    private DateTime _lastRefresh = DateTime.MinValue;
    private int _refreshing;
    private bool _disposed;
    private bool _failedOnce;

    /// <summary>Vrai si le point (écran, pixels physiques) est sur une icône du bureau.</summary>
    public bool IsOverIcon(DesktopWindows desktop, POINT p)
    {
        if (DateTime.UtcNow - _lastRefresh > MaxAge)
        {
            RefreshAsync(desktop.ListView);
        }

        foreach (var r in _icons)
        {
            if (r.Contains(p))
            {
                return true;
            }
        }

        return false;
    }

    private void RefreshAsync(IntPtr listView)
    {
        if (_disposed || Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            return;
        }

        _lastRefresh = DateTime.UtcNow;
        Task.Run(() =>
        {
            try
            {
                _icons = ReadIcons(listView);
            }
            catch (Exception ex)
            {
                if (!_failedOnce)
                {
                    _failedOnce = true;
                    Log.Debug("[icônes] lecture MSAA impossible : " + ex.Message);
                }

                _icons = Array.Empty<RECT>();
            }
            finally
            {
                Interlocked.Exchange(ref _refreshing, 0);
            }
        });
    }

    private static RECT[] ReadIcons(IntPtr listView)
    {
        if (listView == IntPtr.Zero || !User32.IsWindow(listView) || !User32.IsWindowVisible(listView))
        {
            return Array.Empty<RECT>();
        }

        var iid = Oleacc.IID_IAccessible;
        if (Oleacc.AccessibleObjectFromWindow(listView, Oleacc.OBJID_CLIENT, ref iid, out var obj) != 0 || obj is not IAccessible acc)
        {
            return Array.Empty<RECT>();
        }

        try
        {
            var count = Math.Min(acc.get_accChildCount(), 2000);
            var list = new List<RECT>(count);
            for (var i = 1; i <= count; i++)
            {
                object child = i;
                try
                {
                    var state = acc.get_accState(child);
                    if (state is int s && (s & STATE_SYSTEM_INVISIBLE) != 0)
                    {
                        continue;
                    }

                    acc.accLocation(out var x, out var y, out var w, out var h, child);
                    if (w > 0 && h > 0)
                    {
                        list.Add(RECT.FromXYWH(x, y, w, h));
                    }
                }
                catch (COMException)
                {
                    // Élément disparu entre-temps : on l'ignore.
                }
            }

            return list.ToArray();
        }
        finally
        {
            Marshal.ReleaseComObject(acc);
        }
    }

    public void Dispose()
    {
        _disposed = true;
    }
}
