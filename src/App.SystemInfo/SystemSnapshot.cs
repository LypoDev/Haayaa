namespace Haayaa.SystemInfo;

/// <summary>Instantané de l'état du système, envoyé aux widgets ayant la permission « system.read ».</summary>
public sealed record SystemSnapshot(
    long Timestamp,
    CpuInfo Cpu,
    MemoryInfo Memory,
    IReadOnlyList<GpuInfo> Gpus,
    IReadOnlyList<DiskInfo> Disks,
    DiskIoInfo? DiskIo,
    NetworkInfo Network,
    BatteryInfo Battery);

/// <param name="Usage">Utilisation totale en % (comme le Gestionnaire des tâches).</param>
/// <param name="Cores">Utilisation par processeur logique, en %.</param>
/// <param name="SpeedMHz">Fréquence actuelle estimée (MHz), si disponible.</param>
public sealed record CpuInfo(string Name, int LogicalProcessors, double Usage, IReadOnlyList<double> Cores, double? SpeedMHz);

/// <summary>Mémoire physique, en octets.</summary>
public sealed record MemoryInfo(ulong Total, ulong Used, ulong Available, double Usage);

/// <param name="Usage">Utilisation en % (moteur le plus chargé), si disponible.</param>
/// <param name="MemoryUsed">Mémoire dédiée utilisée (octets), si disponible.</param>
public sealed record GpuInfo(string Name, double? Usage, ulong? MemoryUsed, ulong MemoryTotal);

/// <summary>Volume (lecteur) : tailles en octets, utilisation en %.</summary>
public sealed record DiskInfo(string Name, string Label, string Format, ulong Total, ulong Free, double Usage);

/// <summary>Activité des disques physiques (tous disques confondus).</summary>
public sealed record DiskIoInfo(double ReadBytesPerSec, double WriteBytesPerSec, double ActiveTime);

public sealed record NetworkInfo(double DownloadBytesPerSec, double UploadBytesPerSec, IReadOnlyList<NetworkInterfaceInfo> Interfaces);

public sealed record NetworkInterfaceInfo(string Name, string Type, double DownloadBytesPerSec, double UploadBytesPerSec, long? SpeedBitsPerSec);

/// <param name="Present">Une batterie est présente.</param>
/// <param name="RemainingSeconds">Autonomie restante estimée (secondes), si connue.</param>
public sealed record BatteryInfo(bool Present, double? Percent, bool Charging, bool PluggedIn, int? RemainingSeconds, bool BatterySaver);
