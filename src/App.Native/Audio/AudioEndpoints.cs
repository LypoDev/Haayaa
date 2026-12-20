using System.Runtime.InteropServices;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Audio;

/// <summary>Sortie audio (haut-parleurs, casque…).</summary>
public sealed record AudioDevice(string Id, string Name, bool IsDefault);

/// <summary>État de la sortie audio par défaut.</summary>
/// <param name="Volume">Volume principal, de 0 à 1.</param>
public sealed record AudioState(bool Available, string? DeviceId, string? DeviceName, float Volume, bool Muted);

/// <summary>
/// Volume de la sortie audio par défaut (Core Audio : IMMDeviceEnumerator, IAudioEndpointVolume) et choix de la
/// sortie par défaut. Les objets COM sont créés à chaque appel (opérations rares et rapides) : pas d'état partagé
/// entre threads. Les changements faits ailleurs (touches multimédia, autre application) sont détectés par
/// interrogation régulière côté interface.
/// </summary>
public static class AudioEndpoints
{
    private const int eRender = 0;
    private const int eConsole = 0;
    private const int eMultimedia = 1;
    private const int eCommunications = 2;
    private const uint DEVICE_STATE_ACTIVE = 0x1;
    private const uint STGM_READ = 0;
    private const uint CLSCTX_ALL = 23;
    private const int E_NOTFOUND = unchecked((int)0x80070490);

    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid CLSID_PolicyConfigClient = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly PROPERTYKEY PKEY_Device_FriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    /// <summary>Volume, sourdine et nom de la sortie par défaut.</summary>
    public static AudioState GetState()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            enumerator = CreateEnumerator();
            var hr = enumerator.GetDefaultAudioEndpoint(eRender, eMultimedia, out device);
            if (hr != 0 || device is null)
            {
                return new AudioState(false, null, null, 0, false);
            }

            volume = Activate(device);
            float level = 0;
            var muted = false;
            if (volume is not null)
            {
                volume.GetMasterVolumeLevelScalar(out level);
                volume.GetMute(out muted);
            }

            device.GetId(out var idPtr);
            var id = TakeString(idPtr);
            return new AudioState(volume is not null, id, ReadName(device), Math.Clamp(level, 0f, 1f), muted);
        }
        catch (Exception ex)
        {
            Log.Debug("[son] lecture de l'état : " + ex.Message);
            return new AudioState(false, null, null, 0, false);
        }
        finally
        {
            Release(volume);
            Release(device);
            Release(enumerator);
        }
    }

    /// <summary>Règle le volume (0 à 1) de la sortie par défaut ; un volume non nul retire la sourdine.</summary>
    public static bool SetVolume(float level)
    {
        return WithVolume(v =>
        {
            var empty = Guid.Empty;
            v.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref empty);
            if (level > 0)
            {
                v.GetMute(out var muted);
                if (muted)
                {
                    v.SetMute(false, ref empty);
                }
            }
        });
    }

    /// <summary>Active ou coupe la sourdine de la sortie par défaut.</summary>
    public static bool SetMute(bool mute)
    {
        return WithVolume(v =>
        {
            var empty = Guid.Empty;
            v.SetMute(mute, ref empty);
        });
    }

    /// <summary>Sorties audio actives, la sortie par défaut marquée.</summary>
    public static List<AudioDevice> GetOutputs()
    {
        var list = new List<AudioDevice>();
        IMMDeviceEnumerator? enumerator = null;
        IMMDeviceCollection? collection = null;
        try
        {
            enumerator = CreateEnumerator();
            string? defaultId = null;
            if (enumerator.GetDefaultAudioEndpoint(eRender, eMultimedia, out var def) == 0 && def is not null)
            {
                def.GetId(out var p);
                defaultId = TakeString(p);
                Release(def);
            }

            if (enumerator.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out collection) != 0 || collection is null)
            {
                return list;
            }

            collection.GetCount(out var count);
            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var device) != 0 || device is null)
                {
                    continue;
                }

                try
                {
                    device.GetId(out var p);
                    var id = TakeString(p);
                    if (id is not null)
                    {
                        list.Add(new AudioDevice(id, ReadName(device) ?? id, string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)));
                    }
                }
                finally
                {
                    Release(device);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug("[son] liste des sorties : " + ex.Message);
        }
        finally
        {
            Release(collection);
            Release(enumerator);
        }

        return list.OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Fait de <paramref name="deviceId"/> la sortie par défaut (tous les rôles), comme le panneau Son de Windows.
    /// Interface IPolicyConfig : non documentée mais stable depuis Windows 7 (utilisée par Windows lui-même).
    /// </summary>
    public static bool SetDefaultOutput(string deviceId)
    {
        object? instance = null;
        try
        {
            var type = Type.GetTypeFromCLSID(CLSID_PolicyConfigClient, throwOnError: true)!;
            instance = Activator.CreateInstance(type);
            if (instance is not IPolicyConfig config)
            {
                return false;
            }

            foreach (var role in new[] { eConsole, eMultimedia, eCommunications })
            {
                var hr = config.SetDefaultEndpoint(deviceId, role);
                if (hr != 0)
                {
                    Log.Warn($"[son] changement de sortie refusé (0x{hr:X8})");
                    return false;
                }
            }

            Log.Info("[son] sortie audio par défaut changée");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("[son] changement de sortie impossible : " + ex.Message);
            return false;
        }
        finally
        {
            Release(instance);
        }
    }

    // ------------------------------------------------------------------ Aides

    private static bool WithVolume(Action<IAudioEndpointVolume> action)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            enumerator = CreateEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(eRender, eMultimedia, out device) != 0 || device is null)
            {
                return false;
            }

            volume = Activate(device);
            if (volume is null)
            {
                return false;
            }

            action(volume);
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug("[son] réglage du volume : " + ex.Message);
            return false;
        }
        finally
        {
            Release(volume);
            Release(device);
            Release(enumerator);
        }
    }

    private static IMMDeviceEnumerator CreateEnumerator()
    {
        var type = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator, throwOnError: true)!;
        return (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
    }

    private static IAudioEndpointVolume? Activate(IMMDevice device)
    {
        var iid = IID_IAudioEndpointVolume;
        return device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) == 0 ? obj as IAudioEndpointVolume : null;
    }

    private static string? ReadName(IMMDevice device)
    {
        if (device.OpenPropertyStore(STGM_READ, out var store) != 0 || store is null)
        {
            return null;
        }

        try
        {
            return Shell32.GetString(store, PKEY_Device_FriendlyName);
        }
        finally
        {
            Release(store);
        }
    }

    private static string? TakeString(IntPtr p)
    {
        if (p == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(p);
        }
        finally
        {
            Marshal.FreeCoTaskMem(p);
        }
    }

    private static void Release(object? com)
    {
        if (com is not null && Marshal.IsComObject(com))
        {
            Marshal.ReleaseComObject(com);
        }
    }

    // ------------------------------------------------------------------ Interfaces COM (mmdeviceapi.h, endpointvolume.h)

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);

        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);

        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);

        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);

        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);

        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);

        [PreserveSig] int GetId(out IntPtr id);

        [PreserveSig] int GetState(out uint state);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);

        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);

        [PreserveSig] int GetChannelCount(out uint count);

        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);

        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);

        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);

        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);

        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid eventContext);

        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);

        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);

        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);

        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);

        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);

        [PreserveSig] int GetVolumeStepInfo(out uint step, out uint stepCount);

        [PreserveSig] int VolumeStepUp(ref Guid eventContext);

        [PreserveSig] int VolumeStepDown(ref Guid eventContext);

        [PreserveSig] int QueryHardwareSupport(out uint mask);

        [PreserveSig] int GetVolumeRange(out float minDb, out float maxDb, out float incrementDb);
    }

    /// <summary>IPolicyConfig (Windows 7 et suivants) : seule la méthode SetDefaultEndpoint est utilisée.</summary>
    [ComImport]
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, out IntPtr format);

        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool useDefault, out IntPtr format);

        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId);

        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr endpointFormat, IntPtr mixFormat);

        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool useDefault, out long defaultPeriod, out long minimumPeriod);

        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ref long period);

        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr mode);

        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr mode);

        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool fxStore, ref PROPERTYKEY key, out PROPVARIANT value);

        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool fxStore, ref PROPERTYKEY key, ref PROPVARIANT value);

        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);

        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool visible);
    }
}
