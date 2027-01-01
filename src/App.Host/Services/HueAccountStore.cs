using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Hue;
using Haayaa.Core.Settings;

namespace Haayaa.Host.Services;

/// <summary>
/// Pont Hue associé, dans settings.json. Sa clé y est chiffrée par Windows (DPAPI) : seul le compte de l'utilisateur, sur cet
/// ordinateur, peut la lire.
/// </summary>
internal sealed class HueAccountStore
{
    private static readonly byte[] s_purpose = Encoding.UTF8.GetBytes("Haayaa : clé du pont Hue");

    private readonly SettingsStore _settings;

    public HueAccountStore(SettingsStore settings)
    {
        _settings = settings;
    }

    public HueBridgeAccount? Load()
    {
        var hue = _settings.Current.Hue;
        if (string.IsNullOrEmpty(hue.BridgeId) || string.IsNullOrEmpty(hue.Host) || string.IsNullOrEmpty(hue.Key))
        {
            return null;
        }

        try
        {
            var key = ProtectedData.Unprotect(Convert.FromBase64String(hue.Key), s_purpose, DataProtectionScope.CurrentUser);
            return new HueBridgeAccount(new HueBridgeAddress(hue.BridgeId, hue.Host, hue.Port), Encoding.UTF8.GetString(key), hue.Certificate);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            // Réglages repris d'un autre ordinateur ou d'un autre compte Windows.
            Log.Warn($"[hue] clé du pont illisible, association à refaire ({ex.Message})");
            return null;
        }
    }

    /// <summary>Retient le pont, ou l'oublie (null). Les réglages se modifient sur le fil de l'interface.</summary>
    public void Save(HueBridgeAccount? account)
    {
        var hue = account is null
            ? new HueSettings()
            : new HueSettings
            {
                BridgeId = account.Address.Id,
                Host = account.Address.Host,
                Port = account.Address.Port,
                Key = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(account.Key), s_purpose, DataProtectionScope.CurrentUser)),
                Certificate = account.Certificate,
            };
        Application.Current.Dispatcher.Invoke(() => _settings.Update(s => s.Hue = hue));
    }
}
