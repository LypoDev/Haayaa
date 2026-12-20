using System.Runtime.InteropServices;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Monitors;

/// <summary>
/// Description d'un moniteur. <see cref="Key"/> est un identifiant stable (chemin d'interface du périphérique)
/// qui permet de retrouver la disposition d'un écran après débranchement / rebranchement.
/// </summary>
public sealed record DisplayMonitor(
    IntPtr Handle,
    string DeviceName,
    string Key,
    string FriendlyName,
    RECT Bounds,
    RECT WorkArea,
    uint Dpi,
    bool IsPrimary)
{
    /// <summary>Facteur d'échelle (1.0 = 96 ppp).</summary>
    public double Scale => Dpi / 96.0;

    /// <summary>Largeur en pixels indépendants (DIP).</summary>
    public double WidthDip => Bounds.Width / Scale;

    /// <summary>Hauteur en pixels indépendants (DIP).</summary>
    public double HeightDip => Bounds.Height / Scale;

    public override string ToString() =>
        $"{FriendlyName} ({DeviceName}) {Bounds} travail={WorkArea} {Dpi} ppp ({Scale * 100:0}%)" + (IsPrimary ? " [principal]" : string.Empty);
}

/// <summary>Énumération des moniteurs (positions physiques et DPI effectif par moniteur).</summary>
public static class DisplayMonitors
{
    public static IReadOnlyList<DisplayMonitor> GetAll()
    {
        var friendly = SafeGetFriendlyNames();
        var list = new List<DisplayMonitor>();

        User32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref RECT rect, IntPtr data) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>(), szDevice = string.Empty };
            if (!User32.GetMonitorInfo(hMon, ref mi))
            {
                return true;
            }

            uint dpi = 96;
            try
            {
                if (Shcore.GetDpiForMonitor(hMon, Win32.MDT_EFFECTIVE_DPI, out var dx, out _) == 0 && dx > 0)
                {
                    dpi = dx;
                }
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }

            var (path, description) = GetMonitorDevice(mi.szDevice);
            var key = !string.IsNullOrEmpty(path)
                ? path.ToLowerInvariant()
                : $"{mi.szDevice}|{mi.rcMonitor.Width}x{mi.rcMonitor.Height}".ToLowerInvariant();

            string name = mi.szDevice;
            if (!string.IsNullOrEmpty(path) && friendly.TryGetValue(path.ToLowerInvariant(), out var fn) && !string.IsNullOrWhiteSpace(fn))
            {
                name = fn;
            }
            else if (!string.IsNullOrWhiteSpace(description))
            {
                name = description!;
            }

            list.Add(new DisplayMonitor(hMon, mi.szDevice, key, name, mi.rcMonitor, mi.rcWork, dpi,
                (mi.dwFlags & Win32.MONITORINFOF_PRIMARY) != 0));
            return true;
        }, IntPtr.Zero);

        // Ordre stable : principal d'abord, puis de gauche à droite.
        return list.OrderByDescending(m => m.IsPrimary).ThenBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToList();
    }

    /// <summary>Moniteur contenant le point (ou le plus proche).</summary>
    public static DisplayMonitor? FromPoint(IReadOnlyList<DisplayMonitor> monitors, POINT p)
    {
        foreach (var m in monitors)
        {
            if (m.Bounds.Contains(p))
            {
                return m;
            }
        }

        var handle = User32.MonitorFromPoint(p, Win32.MONITOR_DEFAULTTONEAREST);
        return monitors.FirstOrDefault(m => m.Handle == handle) ?? monitors.FirstOrDefault();
    }

    /// <summary>Signature permettant de détecter rapidement un changement de configuration.</summary>
    public static string Signature(IReadOnlyList<DisplayMonitor> monitors) =>
        string.Join(";", monitors.Select(m => $"{m.Key}@{m.Bounds}/{m.WorkArea}/{m.Dpi}"));

    private static (string? Path, string? Description) GetMonitorDevice(string adapterDeviceName)
    {
        var dd = new DISPLAY_DEVICE
        {
            cb = Marshal.SizeOf<DISPLAY_DEVICE>(),
            DeviceName = string.Empty,
            DeviceString = string.Empty,
            DeviceID = string.Empty,
            DeviceKey = string.Empty,
        };

        // Index 0 : premier moniteur relié à cet adaptateur. Avec EDD_GET_DEVICE_INTERFACE_NAME, DeviceID
        // contient le chemin d'interface (\\?\DISPLAY#...), stable pour un écran donné sur un port donné.
        if (User32.EnumDisplayDevices(adapterDeviceName, 0, ref dd, Win32.EDD_GET_DEVICE_INTERFACE_NAME))
        {
            return (dd.DeviceID, dd.DeviceString);
        }

        return (null, null);
    }

    private static Dictionary<string, string> SafeGetFriendlyNames()
    {
        try
        {
            return DisplayConfig.GetMonitorFriendlyNames();
        }
        catch (Exception ex)
        {
            Log.Debug("Noms d'écrans indisponibles : " + ex.Message);
            return new Dictionary<string, string>();
        }
    }
}

/// <summary>API DisplayConfig : récupère le nom commercial des écrans (ex. « DELL U2720Q »).</summary>
internal static class DisplayConfig
{
    private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    private const int DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public int type;
        public int size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements, [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    public static Dictionary<string, string> GetMonitorFriendlyNames()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var numPaths, out var numModes) != 0)
        {
            return result;
        }

        var paths = new DISPLAYCONFIG_PATH_INFO[numPaths];
        var modes = new DISPLAYCONFIG_MODE_INFO[numModes];
        if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref numPaths, paths, ref numModes, modes, IntPtr.Zero) != 0)
        {
            return result;
        }

        for (var i = 0; i < numPaths; i++)
        {
            var name = new DISPLAYCONFIG_TARGET_DEVICE_NAME
            {
                header =
                {
                    type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                    size = Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                    adapterId = paths[i].targetInfo.adapterId,
                    id = paths[i].targetInfo.id,
                },
                monitorFriendlyDeviceName = string.Empty,
                monitorDevicePath = string.Empty,
            };

            if (DisplayConfigGetDeviceInfo(ref name) == 0 && !string.IsNullOrEmpty(name.monitorDevicePath))
            {
                result[name.monitorDevicePath.ToLowerInvariant()] = name.monitorFriendlyDeviceName;
            }
        }

        return result;
    }
}
