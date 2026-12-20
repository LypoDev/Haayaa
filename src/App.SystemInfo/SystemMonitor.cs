using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;
using Microsoft.Win32;

namespace Haayaa.SystemInfo;

/// <summary>
/// Collecte périodique (1 s) des informations système, uniquement tant qu'au moins un widget est abonné.
/// L'événement <see cref="Updated"/> est déclenché sur un thread du pool.
/// </summary>
public sealed class SystemMonitor : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    private readonly object _sampleLock = new();
    private readonly object _subLock = new();
    private readonly Timer _timer;
    private int _subscribers;
    private bool _disposed;

    private PerformanceCounterQuery? _pdh;
    private bool _pdhInitialized;
    private DateTime _lastCollect = DateTime.MinValue;

    private (ulong Idle, ulong Kernel, ulong User)? _lastSystemTimes;
    private Ntdll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[]? _lastCoreTimes;
    private Dictionary<string, (long Rx, long Tx)> _lastNet = new();
    private DateTime _lastNetTime = DateTime.MinValue;
    private List<DiskInfo> _disks = new();
    private DateTime _disksTime = DateTime.MinValue;
    private List<(string Name, LUID Luid, ulong Memory)>? _adapters;

    private readonly string _cpuName;
    private readonly int _logicalProcessors = Environment.ProcessorCount;

    public SystemMonitor()
    {
        _cpuName = ReadCpuName();
        _timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Dernier instantané collecté.</summary>
    public SystemSnapshot? Latest { get; private set; }

    /// <summary>Nouvel instantané (thread du pool).</summary>
    public event Action<SystemSnapshot>? Updated;

    public int SubscriberCount
    {
        get
        {
            lock (_subLock)
            {
                return _subscribers;
            }
        }
    }

    public void AddSubscriber()
    {
        lock (_subLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_subscribers++ == 0)
            {
                Log.Info("[système] collecte démarrée (1 s)");
                _timer.Change(TimeSpan.Zero, Interval);
            }
        }
    }

    public void RemoveSubscriber()
    {
        lock (_subLock)
        {
            if (_subscribers == 0)
            {
                return;
            }

            if (--_subscribers == 0 && !_disposed)
            {
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
                Log.Info("[système] collecte arrêtée (plus d'abonné)");
            }
        }
    }

    /// <summary>
    /// Instantané récent : le dernier s'il date de moins de 1,5 s, sinon une nouvelle collecte
    /// (deux mesures espacées de 300 ms pour obtenir des débits valides). Bloquant : appeler hors du thread UI.
    /// </summary>
    public SystemSnapshot GetSnapshot()
    {
        var latest = Latest;
        if (latest is not null && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - latest.Timestamp < 1500)
        {
            return latest;
        }

        lock (_sampleLock)
        {
            if (DateTime.UtcNow - _lastCollect > TimeSpan.FromSeconds(3))
            {
                Sample();
                Thread.Sleep(300);
            }

            return Sample();
        }
    }

    private void Tick()
    {
        if (!Monitor.TryEnter(_sampleLock))
        {
            return; // collecte précédente encore en cours
        }

        try
        {
            if (_disposed || SubscriberCount == 0)
            {
                return;
            }

            var snapshot = Sample();
            Updated?.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            Log.Error("[système] erreur de collecte", ex);
        }
        finally
        {
            Monitor.Exit(_sampleLock);
        }
    }

    // ------------------------------------------------------------------ Collecte

    private SystemSnapshot Sample()
    {
        EnsurePdh();
        var pdhOk = _pdh?.Collect() == true;
        _lastCollect = DateTime.UtcNow;

        var cpu = SampleCpu(pdhOk);
        var memory = SampleMemory();
        var gpus = SampleGpus(pdhOk);
        var disks = SampleDisks();
        var diskIo = SampleDiskIo(pdhOk);
        var network = SampleNetwork();
        var battery = ReadBattery();

        var snapshot = new SystemSnapshot(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), cpu, memory, gpus, disks, diskIo, network, battery);
        Latest = snapshot;
        return snapshot;
    }

    private void EnsurePdh()
    {
        if (_pdhInitialized)
        {
            return;
        }

        _pdhInitialized = true;
        try
        {
            var q = new PerformanceCounterQuery();
            if (!q.IsAvailable)
            {
                Log.Warn("[système] compteurs de performance (PDH) indisponibles : valeurs de repli");
                return;
            }

            q.Add("cpu", @"\Processor Information(*)\% Processor Utility");
            q.Add("cpuPerf", @"\Processor Information(_Total)\% Processor Performance");
            q.Add("cpuFreq", @"\Processor Information(_Total)\Processor Frequency");
            q.Add("gpu", @"\GPU Engine(*)\Utilization Percentage");
            q.Add("gpuMem", @"\GPU Adapter Memory(*)\Dedicated Usage");
            q.Add("diskRead", @"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
            q.Add("diskWrite", @"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
            q.Add("diskIdle", @"\PhysicalDisk(_Total)\% Idle Time");
            _pdh = q;
        }
        catch (Exception ex)
        {
            Log.Warn("[système] initialisation PDH impossible", ex);
        }
    }

    private CpuInfo SampleCpu(bool pdhOk)
    {
        double? total = null;
        List<double>? cores = null;

        if (pdhOk && _pdh!.Has("cpu"))
        {
            var values = _pdh.GetArray("cpu");
            if (values.Count > 0)
            {
                var perCore = new List<(int Group, int Index, double Value)>();
                foreach (var (instance, value) in values)
                {
                    if (instance == "_Total")
                    {
                        total = value;
                        continue;
                    }

                    var parts = instance.Split(',');
                    if (parts.Length == 2 && int.TryParse(parts[0], out var g) && int.TryParse(parts[1], out var c))
                    {
                        perCore.Add((g, c, value));
                    }
                }

                cores = perCore.OrderBy(x => x.Group).ThenBy(x => x.Index).Select(x => Math.Clamp(x.Value, 0, 100)).ToList();
            }
        }

        // Repli : temps système (GetSystemTimes) et temps par cœur (NtQuerySystemInformation).
        total ??= SampleSystemTimes();
        if (cores is null || cores.Count == 0)
        {
            cores = SampleCoreTimes();
        }

        double? speed = null;
        if (pdhOk)
        {
            var freq = _pdh!.GetDouble("cpuFreq");
            var perf = _pdh.GetDouble("cpuPerf", noCap: true);
            if (freq is > 0 && perf is > 0)
            {
                speed = Math.Round(freq.Value * perf.Value / 100);
            }
        }

        return new CpuInfo(_cpuName, _logicalProcessors, Math.Round(Math.Clamp(total ?? 0, 0, 100), 1),
            cores.Select(c => Math.Round(c, 1)).ToList(), speed);
    }

    private double? SampleSystemTimes()
    {
        if (!Kernel32.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            return null;
        }

        static ulong ToU(Kernel32.FILETIME f) => ((ulong)f.dwHighDateTime << 32) | f.dwLowDateTime;
        var now = (Idle: ToU(idleFt), Kernel: ToU(kernelFt), User: ToU(userFt));
        var last = _lastSystemTimes;
        _lastSystemTimes = now;
        if (last is null)
        {
            return null;
        }

        var idle = now.Idle - last.Value.Idle;
        var totalTime = now.Kernel - last.Value.Kernel + (now.User - last.Value.User);
        return totalTime == 0 ? 0 : (1.0 - (double)idle / totalTime) * 100.0;
    }

    private List<double> SampleCoreTimes()
    {
        var count = Environment.ProcessorCount;
        var size = Marshal.SizeOf<Ntdll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>();
        var buffer = Marshal.AllocHGlobal(size * count);
        try
        {
            if (Ntdll.NtQuerySystemInformation(Ntdll.SystemProcessorPerformanceInformation, buffer, size * count, out var returned) != 0)
            {
                return new List<double>();
            }

            var n = returned / size;
            var now = new Ntdll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[n];
            for (var i = 0; i < n; i++)
            {
                now[i] = Marshal.PtrToStructure<Ntdll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>(buffer + i * size);
            }

            var last = _lastCoreTimes;
            _lastCoreTimes = now;
            var result = new List<double>(n);
            for (var i = 0; i < n; i++)
            {
                if (last is null || i >= last.Length)
                {
                    result.Add(0);
                    continue;
                }

                var idle = now[i].IdleTime - last[i].IdleTime;
                var total = now[i].KernelTime - last[i].KernelTime + (now[i].UserTime - last[i].UserTime);
                result.Add(total <= 0 ? 0 : Math.Clamp((1.0 - (double)idle / total) * 100, 0, 100));
            }

            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static MemoryInfo SampleMemory()
    {
        var status = new Kernel32.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Kernel32.MEMORYSTATUSEX>() };
        if (!Kernel32.GlobalMemoryStatusEx(ref status))
        {
            return new MemoryInfo(0, 0, 0, 0);
        }

        var used = status.ullTotalPhys - status.ullAvailPhys;
        var usage = status.ullTotalPhys == 0 ? 0 : Math.Round(used * 100.0 / status.ullTotalPhys, 1);
        return new MemoryInfo(status.ullTotalPhys, used, status.ullAvailPhys, usage);
    }

    private List<GpuInfo> SampleGpus(bool pdhOk)
    {
        _adapters ??= EnumerateAdapters();
        if (_adapters.Count == 0)
        {
            return new List<GpuInfo>();
        }

        // Utilisation : somme par (carte, type de moteur), puis maximum par carte (comme le Gestionnaire des tâches).
        var usageByLuid = new Dictionary<ulong, double>();
        var memByLuid = new Dictionary<ulong, ulong>();
        if (pdhOk)
        {
            var perEngine = new Dictionary<(ulong Luid, string Type), double>();
            foreach (var (instance, value) in _pdh!.GetArray("gpu"))
            {
                if (TryParseLuid(instance, out var luid))
                {
                    var type = ExtractAfter(instance, "engtype_") ?? "?";
                    perEngine[(luid, type)] = perEngine.GetValueOrDefault((luid, type)) + value;
                }
            }

            foreach (var ((luid, _), value) in perEngine)
            {
                usageByLuid[luid] = Math.Max(usageByLuid.GetValueOrDefault(luid), value);
            }

            foreach (var (instance, value) in _pdh.GetArray("gpuMem", large: true))
            {
                if (TryParseLuid(instance, out var luid))
                {
                    memByLuid[luid] = memByLuid.GetValueOrDefault(luid) + (ulong)Math.Max(0, value);
                }
            }
        }

        var all = _adapters.Select(a =>
        {
            var key = a.Luid.ToUInt64();
            var hasData = usageByLuid.ContainsKey(key) || memByLuid.ContainsKey(key);
            double? usage = usageByLuid.TryGetValue(key, out var u) ? Math.Round(Math.Clamp(u, 0, 100), 1) : (pdhOk ? 0 : null);
            ulong? mem = memByLuid.TryGetValue(key, out var m) ? m : null;
            return (Info: new GpuInfo(a.Name, usage, mem, a.Memory), HasData: hasData);
        }).ToList();

        // Une même carte peut apparaître sous deux LUID (affichage indirect, carte virtuelle…) :
        // pour des noms identiques, on garde celle qui a des compteurs actifs.
        return all
            .GroupBy(g => (g.Info.Name, g.Info.MemoryTotal))
            .SelectMany(group =>
            {
                var withData = group.Where(g => g.HasData).ToList();
                return (withData.Count > 0 ? withData : group.Take(1)).Select(g => g.Info);
            })
            .ToList();
    }

    private List<DiskInfo> SampleDisks()
    {
        if (DateTime.UtcNow - _disksTime < TimeSpan.FromSeconds(10))
        {
            return _disks;
        }

        _disksTime = DateTime.UtcNow;
        var list = new List<DiskInfo>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady)
                    {
                        continue;
                    }

                    var total = (ulong)d.TotalSize;
                    var free = (ulong)d.TotalFreeSpace;
                    var usage = total == 0 ? 0 : Math.Round((total - free) * 100.0 / total, 1);
                    list.Add(new DiskInfo(d.Name.TrimEnd('\\'), d.VolumeLabel, d.DriveFormat, total, free, usage));
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug("[système] lecteurs : " + ex.Message);
        }

        _disks = list;
        return list;
    }

    private DiskIoInfo? SampleDiskIo(bool pdhOk)
    {
        if (!pdhOk)
        {
            return null;
        }

        var read = _pdh!.GetDouble("diskRead");
        var write = _pdh.GetDouble("diskWrite");
        var idle = _pdh.GetDouble("diskIdle", noCap: true);
        if (read is null && write is null)
        {
            return null;
        }

        var active = idle is null ? 0 : Math.Clamp(100 - idle.Value, 0, 100);
        return new DiskIoInfo(Math.Round(read ?? 0), Math.Round(write ?? 0), Math.Round(active, 1));
    }

    private NetworkInfo SampleNetwork()
    {
        var now = DateTime.UtcNow;
        var elapsed = (now - _lastNetTime).TotalSeconds;
        var current = new Dictionary<string, (long Rx, long Tx)>();
        var interfaces = new List<NetworkInterfaceInfo>();
        double down = 0, up = 0;

        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Unknown)
                {
                    continue;
                }

                IPInterfaceStatistics stats;
                try
                {
                    stats = ni.GetIPStatistics();
                }
                catch (NetworkInformationException)
                {
                    continue;
                }

                var rx = stats.BytesReceived;
                var tx = stats.BytesSent;
                current[ni.Id] = (rx, tx);
                double d = 0, u = 0;
                if (_lastNet.TryGetValue(ni.Id, out var prev) && elapsed is > 0.2 and < 30)
                {
                    d = Math.Max(0, (rx - prev.Rx) / elapsed);
                    u = Math.Max(0, (tx - prev.Tx) / elapsed);
                }

                down += d;
                up += u;
                long? speed = ni.Speed > 0 ? ni.Speed : null;
                interfaces.Add(new NetworkInterfaceInfo(ni.Name, ni.NetworkInterfaceType.ToString(), Math.Round(d), Math.Round(u), speed));
            }
        }
        catch (Exception ex)
        {
            Log.Debug("[système] réseau : " + ex.Message);
        }

        _lastNet = current;
        _lastNetTime = now;
        return new NetworkInfo(Math.Round(down), Math.Round(up), interfaces);
    }

    /// <summary>État de la batterie (absente sur un ordinateur de bureau).</summary>
    public static BatteryInfo ReadBattery()
    {
        if (!Kernel32.GetSystemPowerStatus(out var s))
        {
            return new BatteryInfo(false, null, false, true, null, false);
        }

        var present = (s.BatteryFlag & 128) == 0 && s.BatteryFlag != 255;
        double? percent = s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : null;
        var plugged = s.ACLineStatus == 1;
        var charging = (s.BatteryFlag & 8) != 0;
        int? remaining = s.BatteryLifeTime >= 0 ? s.BatteryLifeTime : null;
        var saver = s.SystemStatusFlag == 1;
        return new BatteryInfo(present, present ? percent : null, charging, plugged, present ? remaining : null, saver);
    }

    // ------------------------------------------------------------------ Aides

    private static string ReadCpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var name = key?.GetValue("ProcessorNameString") as string;
            if (!string.IsNullOrWhiteSpace(name))
            {
                return string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            }
        }
        catch (Exception)
        {
        }

        return "Processeur";
    }

    private static List<(string Name, LUID Luid, ulong Memory)> EnumerateAdapters()
    {
        var result = new List<(string, LUID, ulong)>();
        try
        {
            var iid = Dxgi.IID_IDXGIFactory1;
            if (Dxgi.CreateDXGIFactory1(ref iid, out var ptr) != 0 || ptr == IntPtr.Zero)
            {
                return result;
            }

            var factory = (Dxgi.IDXGIFactory1)Marshal.GetObjectForIUnknown(ptr);
            Marshal.Release(ptr);
            try
            {
                for (uint i = 0; i < 16; i++)
                {
                    if (factory.EnumAdapters1(i, out var adapter) != 0 || adapter is null)
                    {
                        break;
                    }

                    try
                    {
                        if (adapter.GetDesc1(out var desc) == 0 && (desc.Flags & Dxgi.DXGI_ADAPTER_FLAG_SOFTWARE) == 0 &&
                            !(desc.VendorId == 0x1414 && desc.DeviceId == 0x8C))
                        {
                            var luid = desc.AdapterLuid.ToUInt64();
                            if (!result.Any(r => r.Item2.ToUInt64() == luid))
                            {
                                result.Add((desc.Description.Trim(), desc.AdapterLuid, (ulong)desc.DedicatedVideoMemory));
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(adapter);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
        }
        catch (Exception ex)
        {
            Log.Debug("[système] DXGI : " + ex.Message);
        }

        Log.Info("[système] cartes graphiques : " + (result.Count == 0 ? "aucune" : string.Join(" ; ", result.Select(r => r.Item1))));
        return result;
    }

    /// <summary>Extrait le LUID d'un nom d'instance « …luid_0x00000000_0x0000D1B5… ».</summary>
    internal static bool TryParseLuid(string instance, out ulong luid)
    {
        luid = 0;
        var idx = instance.IndexOf("luid_0x", StringComparison.OrdinalIgnoreCase);
        if (idx < 0 || instance.Length < idx + 26)
        {
            return false;
        }

        var high = instance.Substring(idx + 7, 8);
        var low = instance.Substring(idx + 18, 8);
        if (!uint.TryParse(high, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ||
            !uint.TryParse(low, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var l))
        {
            return false;
        }

        luid = ((ulong)h << 32) | l;
        return true;
    }

    private static string? ExtractAfter(string text, string marker)
    {
        var idx = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return idx < 0 ? null : text[(idx + marker.Length)..];
    }

    public void Dispose()
    {
        lock (_subLock)
        {
            _disposed = true;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
            _timer.Dispose();
        }

        lock (_sampleLock)
        {
            _pdh?.Dispose();
            _pdh = null;
        }
    }
}
