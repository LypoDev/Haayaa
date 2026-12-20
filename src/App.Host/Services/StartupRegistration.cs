using Haayaa.Core;
using Haayaa.Core.Diagnostics;
using Microsoft.Win32;

namespace Haayaa.Host.Services;

/// <summary>Lancement au démarrage de Windows (clé « Run » de l'utilisateur courant, sans droits administrateur).</summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Argument ajouté au lancement automatique (démarrage discret).</summary>
    public const string AutoStartArgument = "--autostart";

    public static string? ExecutablePath => Environment.ProcessPath;

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(AppInfo.Name) is string value &&
                   ExecutablePath is { } exe && value.Contains(exe, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Log.Debug("[démarrage] lecture de la clé Run impossible : " + ex.Message);
            return false;
        }
    }

    /// <summary>Désinstallation : retire le lancement avec Windows s'il désigne cet exécutable (et lui seul).</summary>
    public static bool RemoveIfTargets(string? exe)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (exe is null || key?.GetValue(AppInfo.Name) is not string value || !value.Contains(exe, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            key.DeleteValue(AppInfo.Name, throwOnMissingValue: false);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("[démarrage] retrait de la clé Run impossible", ex);
            return false;
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled)
            {
                if (ExecutablePath is not { } exe)
                {
                    return false;
                }

                key.SetValue(AppInfo.Name, $"\"{exe}\" {AutoStartArgument}", RegistryValueKind.String);
            }
            else if (key.GetValue(AppInfo.Name) is not null)
            {
                key.DeleteValue(AppInfo.Name, throwOnMissingValue: false);
            }

            Log.Info($"[démarrage] lancement avec Windows {(enabled ? "activé" : "désactivé")}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("[démarrage] modification de la clé Run impossible", ex);
            return false;
        }
    }
}
