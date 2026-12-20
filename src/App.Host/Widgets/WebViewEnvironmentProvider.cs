using System.Globalization;
using Haayaa.Core.Diagnostics;
using Microsoft.Web.WebView2.Core;

namespace Haayaa.Host.Widgets;

/// <summary>
/// Fournit les environnements WebView2 partagés par les widgets :
/// <list type="bullet">
/// <item><b>hors ligne</b> (par défaut) : tout le trafic réseau part vers un proxy inexistant et WebRTC est limité
///       au proxy — un widget sans permission « network » ne peut joindre aucun serveur ;</item>
/// <item><b>réseau</b> : pour les widgets ayant obtenu la permission « network ».</item>
/// </list>
/// Chaque instance de widget utilise ensuite son propre <i>profil</i> WebView2 (dossier de données isolé :
/// cookies, localStorage, cache), ce qui évite de lancer un navigateur complet par widget.
/// </summary>
public sealed class WebViewEnvironmentProvider
{
    private readonly string _rootDir;
    private readonly object _lock = new();
    private Task<CoreWebView2Environment>? _offline;
    private Task<CoreWebView2Environment>? _online;

    public WebViewEnvironmentProvider(string rootDir)
    {
        _rootDir = rootDir;
    }

    /// <summary>Le processus navigateur d'un environnement s'est arrêté (les widgets concernés doivent être recréés).</summary>
    public event Action<bool>? BrowserProcessExited;

    /// <summary>Version du runtime WebView2 installé, ou null s'il est absent.</summary>
    public static string? GetRuntimeVersion()
    {
        try
        {
            return CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return null;
        }
        catch (Exception ex)
        {
            Log.Warn("Impossible de déterminer la version de WebView2", ex);
            return null;
        }
    }

    /// <summary>Arguments supplémentaires du navigateur (tests : désactive la mise en veille des widgets masqués).</summary>
    public List<string> AdditionalArguments { get; } = new();

    public Task<CoreWebView2Environment> GetAsync(bool network)
    {
        lock (_lock)
        {
            if (network)
            {
                return _online ??= CreateAsync(true);
            }

            return _offline ??= CreateAsync(false);
        }
    }

    /// <summary>Dossier de données d'un environnement (les profils des widgets y sont créés).</summary>
    public string GetUserDataFolder(bool network) => Path.Combine(_rootDir, network ? "Network" : "Offline");

    private async Task<CoreWebView2Environment> CreateAsync(bool network)
    {
        var args = new List<string>
        {
            // Les widgets sont des éléments d'interface : pas besoin de geste utilisateur pour jouer un son (fin de minuteur).
            "--autoplay-policy=no-user-gesture-required",
        };

        args.AddRange(AdditionalArguments);

        if (!network)
        {
            // Proxy inexistant (port « discard ») : aucune requête réseau ne peut aboutir, y compris vers localhost.
            args.Add("--proxy-server=http://127.0.0.1:9");
            args.Add("--proxy-bypass-list=<-loopback>");
            // WebRTC ne doit utiliser que le proxy (donc rien) : pas de fuite par UDP.
            args.Add("--force-webrtc-ip-handling-policy=disable_non_proxied_udp");
        }

        var options = new CoreWebView2EnvironmentOptions(string.Join(' ', args))
        {
            Language = CultureInfo.CurrentUICulture.Name,
            AllowSingleSignOnUsingOSPrimaryAccount = false,
            ExclusiveUserDataFolderAccess = false,
            AreBrowserExtensionsEnabled = false,
            EnableTrackingPrevention = true,
            ScrollBarStyle = CoreWebView2ScrollbarStyle.FluentOverlay,
        };

        var folder = GetUserDataFolder(network);
        Directory.CreateDirectory(folder);
        var env = await CoreWebView2Environment.CreateAsync(null, folder, options);
        Log.Info($"[webview2] environnement « {(network ? "réseau" : "hors ligne")} » prêt (runtime {env.BrowserVersionString})");

        env.BrowserProcessExited += (_, e) =>
        {
            Log.Warn($"[webview2] processus navigateur « {(network ? "réseau" : "hors ligne")} » terminé ({e.BrowserProcessExitKind})");
            lock (_lock)
            {
                if (network)
                {
                    _online = null;
                }
                else
                {
                    _offline = null;
                }
            }

            BrowserProcessExited?.Invoke(network);
        };

        return env;
    }
}
