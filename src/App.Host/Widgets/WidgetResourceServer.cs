using Haayaa.Core;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Widgets;
using Microsoft.Web.WebView2.Core;

namespace Haayaa.Host.Widgets;

/// <summary>
/// Sert le contenu des widgets via des origines HTTPS virtuelles (interception WebResourceRequested) :
/// <list type="bullet">
/// <item><c>https://widget.haayaa.example/…</c> : fichiers du dossier du widget (et rien d'autre) ;</item>
/// <item><c>https://app.haayaa.example/sdk/…</c> : SDK partagé (CSS/JS) ;</item>
/// <item><c>https://app.haayaa.example/backdrop/…</c> : fond d'écran flouté (« verre dépoli »).</item>
/// </list>
/// Pour un widget hors ligne, toute autre requête HTTP(S)/WS est refusée (403).
/// </summary>
public sealed class WidgetResourceServer
{
    private static readonly Dictionary<string, string> s_mime = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".htm"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".mjs"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".map"] = "application/json; charset=utf-8",
        [".txt"] = "text/plain; charset=utf-8",
        [".xml"] = "application/xml",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".avif"] = "image/avif",
        [".ico"] = "image/x-icon",
        [".bmp"] = "image/bmp",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
        [".ttf"] = "font/ttf",
        [".otf"] = "font/otf",
        [".mp3"] = "audio/mpeg",
        [".wav"] = "audio/wav",
        [".ogg"] = "audio/ogg",
        [".m4a"] = "audio/mp4",
        [".mp4"] = "video/mp4",
        [".webm"] = "video/webm",
        [".wasm"] = "application/wasm",
    };

    private readonly string _sdkDir;

    public WidgetResourceServer(string runtimeDir)
    {
        _sdkDir = Path.GetFullPath(Path.Combine(runtimeDir, "sdk"));
    }

    /// <summary>Fournit l'image de fond floutée d'un moniteur (identifiant → JPEG), si disponible.</summary>
    public Func<string, byte[]?>? BackdropProvider { get; set; }

    /// <summary>Branche l'interception des requêtes sur un widget.</summary>
    public void Attach(WidgetHost host, CoreWebView2 core, CoreWebView2Environment env, bool networkAllowed)
    {
        core.AddWebResourceRequestedFilter(AppInfo.WidgetOrigin + "/*", CoreWebView2WebResourceContext.All);
        core.AddWebResourceRequestedFilter(AppInfo.AppOrigin + "/*", CoreWebView2WebResourceContext.All);
        if (!networkAllowed)
        {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        }

        var blockedLogged = 0;
        core.WebResourceRequested += (_, e) =>
        {
            try
            {
                Handle(host, env, e, networkAllowed, ref blockedLogged);
            }
            catch (Exception ex)
            {
                Log.Error($"[ressources] erreur pour {e.Request.Uri}", ex);
                e.Response = env.CreateWebResourceResponse(null, 500, "Internal Error", "Content-Type: text/plain");
            }
        };
    }

    private void Handle(WidgetHost host, CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e,
        bool networkAllowed, ref int blockedLogged)
    {
        if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri))
        {
            return;
        }

        var origin = uri.GetLeftPart(UriPartial.Authority);
        if (string.Equals(origin, AppInfo.WidgetOrigin, StringComparison.OrdinalIgnoreCase))
        {
            e.Response = ServeWidgetFile(host, env, e.Request.Method, uri.AbsolutePath);
            return;
        }

        if (string.Equals(origin, AppInfo.AppOrigin, StringComparison.OrdinalIgnoreCase))
        {
            e.Response = ServeAppFile(env, e.Request.Method, uri.AbsolutePath);
            return;
        }

        var scheme = uri.Scheme.ToLowerInvariant();
        if (!networkAllowed && scheme is "http" or "https" or "ws" or "wss" or "ftp")
        {
            if (blockedLogged++ < 5)
            {
                Log.Info($"[réseau] {host.WidgetId} : requête bloquée (permission « network » absente) → {uri.GetLeftPart(UriPartial.Path)}");
            }

            e.Response = env.CreateWebResourceResponse(null, 403, "Blocked",
                "Content-Type: text/plain; charset=utf-8\r\nX-Haayaa-Blocked: network-permission");
        }
    }

    private static CoreWebView2WebResourceResponse ServeWidgetFile(WidgetHost host, CoreWebView2Environment env, string method, string path)
    {
        if (!IsReadMethod(method))
        {
            return env.CreateWebResourceResponse(null, 405, "Method Not Allowed", "Allow: GET, HEAD");
        }

        var file = host.Package.ResolveFile(path);
        if (file is null)
        {
            return NotFound(env);
        }

        var ext = Path.GetExtension(file);
        var headers = new List<string>
        {
            "Content-Type: " + (s_mime.TryGetValue(ext, out var mime) ? mime : "application/octet-stream"),
            "Cache-Control: no-cache",
            "X-Content-Type-Options: nosniff",
        };

        if (ext.Equals(".html", StringComparison.OrdinalIgnoreCase) || ext.Equals(".htm", StringComparison.OrdinalIgnoreCase))
        {
            headers.Add("Content-Security-Policy: " + ContentSecurityPolicy.Build(host.Package.Manifest, host.NetworkEnabled));
            headers.Add("Referrer-Policy: no-referrer");
        }

        return env.CreateWebResourceResponse(OpenFile(file, method), 200, "OK", string.Join("\r\n", headers));
    }

    private CoreWebView2WebResourceResponse ServeAppFile(CoreWebView2Environment env, string method, string path)
    {
        if (!IsReadMethod(method))
        {
            return env.CreateWebResourceResponse(null, 405, "Method Not Allowed", "Allow: GET, HEAD");
        }

        if (path.StartsWith("/sdk/", StringComparison.OrdinalIgnoreCase))
        {
            var relative = Uri.UnescapeDataString(path["/sdk/".Length..]).Replace('/', Path.DirectorySeparatorChar);
            string full;
            try
            {
                full = Path.GetFullPath(Path.Combine(_sdkDir, relative));
            }
            catch (Exception)
            {
                return NotFound(env);
            }

            if (!full.StartsWith(_sdkDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            {
                return NotFound(env);
            }

            var ext = Path.GetExtension(full);
            var headers = string.Join("\r\n",
                "Content-Type: " + (s_mime.TryGetValue(ext, out var mime) ? mime : "application/octet-stream"),
                "Cache-Control: no-cache",
                "Access-Control-Allow-Origin: " + AppInfo.WidgetOrigin,
                "X-Content-Type-Options: nosniff");
            return env.CreateWebResourceResponse(OpenFile(full, method), 200, "OK", headers);
        }

        if (path.StartsWith("/backdrop/", StringComparison.OrdinalIgnoreCase))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            var data = BackdropProvider?.Invoke(id);
            if (data is null)
            {
                return NotFound(env);
            }

            // Pas d'en-tête CORS : la page peut afficher l'image (CSS) mais pas lire ses pixels.
            return env.CreateWebResourceResponse(new MemoryStream(data, writable: false), 200, "OK",
                "Content-Type: image/jpeg\r\nCache-Control: max-age=31536000, immutable");
        }

        return NotFound(env);
    }

    private static bool IsReadMethod(string method) =>
        method.Equals("GET", StringComparison.OrdinalIgnoreCase) || method.Equals("HEAD", StringComparison.OrdinalIgnoreCase);

    private static Stream? OpenFile(string file, string method)
    {
        if (method.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new MemoryStream(File.ReadAllBytes(file), writable: false);
    }

    private static CoreWebView2WebResourceResponse NotFound(CoreWebView2Environment env) =>
        env.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain; charset=utf-8");
}
