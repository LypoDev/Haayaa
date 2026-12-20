using System.Text.Json;
using System.Text.Json.Nodes;
using Haayaa.Core;
using Haayaa.Core.Bridge;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.IO;
using Haayaa.Core.Layout;
using Haayaa.Host.Desktop;
using Haayaa.Host.Widgets;
using Haayaa.Native.Interop;
using Haayaa.Native.Windows;
using Microsoft.Web.WebView2.Core;

namespace Haayaa.Host.Edit;

/// <summary>
/// Surface d'édition d'un moniteur : voile, grille magnétique, emplacement cible pendant un déplacement et
/// rappel des commandes. C'est une page interne (Runtime/edit) affichée dans un WebView2 hors ligne,
/// placé SOUS les widgets dans l'hôte du moniteur. Elle n'a accès à aucune API des widgets.
/// </summary>
public sealed class EditSurface : IDisposable
{
    private const string PagePrefix = AppInfo.AppOrigin + "/edit/";

    private readonly WebViewEnvironmentProvider _environments;
    private readonly string _pageDir;
    private CoreWebView2Controller? _controller;
    private JsonObject _state;
    private bool _ready;
    private bool _disposed;

    public EditSurface(MonitorHost host, WebViewEnvironmentProvider environments, string runtimeDir, JsonObject state)
    {
        Host = host;
        _environments = environments;
        _pageDir = Path.GetFullPath(Path.Combine(runtimeDir, "edit"));
        _state = state;

        var b = host.Monitor.Bounds;
        Window = new HostWindow(host.Window.Handle, 0, 0, b.Width, b.Height, "Haayaa.EditSurface " + host.Monitor.DeviceName);
        Window.MouseActivateResult = Win32.MA_NOACTIVATE;
        Window.Resized += (_, _) => UpdateControllerBounds();
        SendToBottom();
    }

    public MonitorHost Host { get; }

    public HostWindow Window { get; }

    /// <summary>Commande envoyée par la page (« exit », « add »…).</summary>
    public event Action<EditSurface, string, JsonElement>? Command;

    public async Task StartAsync()
    {
        try
        {
            var env = await _environments.GetAsync(network: false);
            if (_disposed || !Window.IsAlive)
            {
                return;
            }

            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = "system-edit";
            var controller = await env.CreateCoreWebView2ControllerAsync(Window.Handle, options);
            if (_disposed || !Window.IsAlive)
            {
                controller.Close();
                return;
            }

            _controller = controller;
            controller.DefaultBackgroundColor = System.Drawing.Color.Transparent;
            controller.ShouldDetectMonitorScaleChanges = false;
            controller.RasterizationScale = Host.Scale;
            controller.BoundsMode = CoreWebView2BoundsMode.UseRawPixels;
            UpdateControllerBounds();

            var core = controller.CoreWebView2;
            var s = core.Settings;
            s.AreDevToolsEnabled = false;
            s.AreDefaultContextMenusEnabled = false;
            s.AreDefaultScriptDialogsEnabled = false;
            s.AreHostObjectsAllowed = false;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.IsPinchZoomEnabled = false;
            s.IsSwipeNavigationEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsPasswordAutosaveEnabled = false;

            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = Serve(env, e.Request.Uri, e.Request.Method);
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith(PagePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                }
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.WebMessageReceived += OnMessage;
            core.NavigationCompleted += (_, e) =>
            {
                _ready = e.IsSuccess;
                if (_ready)
                {
                    PostEvent("state", _state);
                }
            };

            var init = "window.__HAAYAA_EDIT__ = " + _state.ToJsonString(JsonDefaults.Messages).Replace("</", "<\\/", StringComparison.Ordinal) + ";";
            await core.AddScriptToExecuteOnDocumentCreatedAsync(init);
            core.Navigate(PagePrefix + "index.html");
        }
        catch (Exception ex)
        {
            Log.Warn($"[édition] surface indisponible sur {Host.Monitor.DeviceName}", ex);
        }
    }

    /// <summary>Met à jour l'état affiché (thème, grille, zone de travail…).</summary>
    public void SetState(JsonObject state)
    {
        _state = state;
        PostEvent("state", state);
    }

    /// <summary>Affiche (ou masque, si null) l'emplacement cible du widget déplacé, en DIP relatifs au moniteur.</summary>
    public void ShowTarget(RectD? rect, bool valid = true)
    {
        PostEvent("target", rect is { } r
            ? new { x = Math.Round(r.X, 1), y = Math.Round(r.Y, 1), width = Math.Round(r.Width, 1), height = Math.Round(r.Height, 1), valid }
            : null);
    }

    public void Toast(string text) => PostEvent("toast", new { text });

    /// <summary>Le moniteur a changé (résolution, DPI).</summary>
    public void UpdateMonitor()
    {
        var b = Host.Monitor.Bounds;
        Window.SetBounds(0, 0, b.Width, b.Height);
        SendToBottom();
        if (_controller is not null)
        {
            _controller.RasterizationScale = Host.Scale;
        }

        UpdateControllerBounds();
    }

    /// <summary>Replace la surface sous tous les widgets.</summary>
    public void SendToBottom()
    {
        if (Window.IsAlive)
        {
            User32.SetWindowPos(Window.Handle, Win32.HWND_BOTTOM, 0, 0, 0, 0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
        }
    }

    private void PostEvent(string name, object? data)
    {
        if (!_ready || _controller?.CoreWebView2 is not { } core)
        {
            return;
        }

        try
        {
            core.PostWebMessageAsJson(BridgeRouter.EventMessage(name, data));
        }
        catch (Exception ex)
        {
            Log.Debug("[édition] envoi impossible : " + ex.Message);
        }
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(PagePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (doc.RootElement.TryGetProperty("cmd", out var cmd) && cmd.GetString() is { Length: > 0 and < 32 } name)
            {
                var args = doc.RootElement.TryGetProperty("args", out var a) ? a.Clone() : default;
                Command?.Invoke(this, name, args);
            }
        }
        catch (Exception ex)
        {
            Log.Debug("[édition] message ignoré : " + ex.Message);
        }
    }

    private CoreWebView2WebResourceResponse? Serve(CoreWebView2Environment env, string url, string method)
    {
        if (!url.StartsWith(PagePrefix, StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !method.Equals("GET", StringComparison.OrdinalIgnoreCase))
        {
            return env.CreateWebResourceResponse(null, 403, "Forbidden", "Content-Type: text/plain");
        }

        var relative = Uri.UnescapeDataString(uri.AbsolutePath["/edit/".Length..]).Replace('/', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(_pageDir, relative));
        if (!full.StartsWith(_pageDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
        {
            return env.CreateWebResourceResponse(null, 404, "Not Found", "Content-Type: text/plain");
        }

        var type = Path.GetExtension(full).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".svg" => "image/svg+xml",
            _ => "application/octet-stream",
        };
        return env.CreateWebResourceResponse(new MemoryStream(File.ReadAllBytes(full), writable: false), 200, "OK",
            $"Content-Type: {type}\r\nCache-Control: no-cache\r\nContent-Security-Policy: default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'");
    }

    private void UpdateControllerBounds()
    {
        if (_controller is null || !Window.IsAlive)
        {
            return;
        }

        var (w, h) = Window.GetClientSize();
        try
        {
            _controller.Bounds = new System.Drawing.Rectangle(0, 0, Math.Max(1, w), Math.Max(1, h));
        }
        catch (Exception)
        {
            // Contrôleur en cours de fermeture.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _controller?.Close();
        }
        catch (Exception)
        {
            // Déjà fermé.
        }

        _controller = null;
        Window.Destroy();
    }
}
