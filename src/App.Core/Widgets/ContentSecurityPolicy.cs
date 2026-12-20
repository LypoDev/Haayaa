namespace Haayaa.Core.Widgets;

/// <summary>
/// Construit l'en-tête Content-Security-Policy appliqué aux pages d'un widget.
/// Sans la permission « network », seules l'origine du widget et celle de l'application (SDK) sont joignables.
/// (L'environnement WebView2 des widgets hors ligne bloque en plus tout le trafic réseau : défense en profondeur.)
/// </summary>
public static class ContentSecurityPolicy
{
    public static string Build(WidgetManifest manifest, bool networkGranted)
    {
        var app = AppInfo.AppOrigin;
        var connect = $"'self' {app}";
        var img = $"'self' data: blob: {app}";
        var media = "'self' data: blob:";
        var font = $"'self' data: {app}";

        if (networkGranted)
        {
            if (manifest.NetworkHosts is { Count: > 0 } hosts)
            {
                var https = string.Join(' ', hosts.Select(h => "https://" + h));
                var wss = string.Join(' ', hosts.Select(h => "wss://" + h));
                connect += $" {https} {wss}";
                img += $" {https}";
                media += $" {https}";
            }
            else
            {
                connect += " https: wss:";
                img += " https:";
                media += " https:";
                font += " https:";
            }
        }

        return string.Join("; ",
            $"default-src 'self' {app}",
            $"script-src 'self' 'unsafe-inline' {app}",
            $"style-src 'self' 'unsafe-inline' {app}",
            $"img-src {img}",
            $"font-src {font}",
            $"media-src {media}",
            $"connect-src {connect}",
            "frame-src 'self'",
            "worker-src 'self' blob:",
            "object-src 'none'",
            "base-uri 'self'",
            "form-action 'none'");
    }
}
