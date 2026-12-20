using System.Runtime.InteropServices;
using Haayaa.Native.Interop;

namespace Haayaa.SystemInfo;

/// <summary>
/// Requête PDH regroupant plusieurs compteurs (noms anglais, indépendants de la langue de Windows).
/// Les compteurs de débit nécessitent deux collectes : la première valeur est ignorée.
/// </summary>
internal sealed class PerformanceCounterQuery : IDisposable
{
    private IntPtr _query;
    private readonly Dictionary<string, IntPtr> _counters = new(StringComparer.Ordinal);

    public PerformanceCounterQuery()
    {
        if (Pdh.PdhOpenQuery(null, IntPtr.Zero, out _query) != Pdh.ERROR_SUCCESS)
        {
            _query = IntPtr.Zero;
        }
    }

    public bool IsAvailable => _query != IntPtr.Zero;

    /// <summary>Ajoute un compteur ; renvoie false s'il n'existe pas sur cette machine.</summary>
    public bool Add(string key, string path)
    {
        if (_query == IntPtr.Zero)
        {
            return false;
        }

        if (Pdh.PdhAddEnglishCounter(_query, path, IntPtr.Zero, out var counter) != Pdh.ERROR_SUCCESS)
        {
            return false;
        }

        _counters[key] = counter;
        return true;
    }

    public bool Has(string key) => _counters.ContainsKey(key);

    public bool Collect() => _query != IntPtr.Zero && Pdh.PdhCollectQueryData(_query) == Pdh.ERROR_SUCCESS;

    /// <summary>Valeur d'un compteur à instance unique.</summary>
    public double? GetDouble(string key, bool noCap = false)
    {
        if (!_counters.TryGetValue(key, out var counter))
        {
            return null;
        }

        var format = Pdh.PDH_FMT_DOUBLE | (noCap ? Pdh.PDH_FMT_NOCAP100 : 0);
        if (Pdh.PdhGetFormattedCounterValue(counter, format, out _, out var value) != Pdh.ERROR_SUCCESS)
        {
            return null;
        }

        return value.CStatus is Pdh.PDH_CSTATUS_VALID_DATA or Pdh.PDH_CSTATUS_NEW_DATA ? value.DoubleValue : null;
    }

    /// <summary>Valeurs d'un compteur à instances multiples (« * ») : nom d'instance → valeur.</summary>
    public List<(string Instance, double Value)> GetArray(string key, bool large = false, bool noCap = false)
    {
        var result = new List<(string, double)>();
        if (!_counters.TryGetValue(key, out var counter))
        {
            return result;
        }

        var format = (large ? Pdh.PDH_FMT_LARGE : Pdh.PDH_FMT_DOUBLE) | (noCap ? Pdh.PDH_FMT_NOCAP100 : 0);
        uint size = 0;
        var status = Pdh.PdhGetFormattedCounterArray(counter, format, ref size, out _, IntPtr.Zero);
        if (status != Pdh.PDH_MORE_DATA || size == 0)
        {
            return result;
        }

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            status = Pdh.PdhGetFormattedCounterArray(counter, format, ref size, out var count, buffer);
            if (status != Pdh.ERROR_SUCCESS)
            {
                return result;
            }

            var itemSize = Marshal.SizeOf<Pdh.PDH_FMT_COUNTERVALUE_ITEM>();
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<Pdh.PDH_FMT_COUNTERVALUE_ITEM>(buffer + i * itemSize);
                if (item.Value.CStatus is not (Pdh.PDH_CSTATUS_VALID_DATA or Pdh.PDH_CSTATUS_NEW_DATA))
                {
                    continue;
                }

                var name = Marshal.PtrToStringUni(item.Name) ?? string.Empty;
                result.Add((name, large ? item.Value.LargeValue : item.Value.DoubleValue));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return result;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            Pdh.PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
    }
}
