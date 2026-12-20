using System.Text.Json.Nodes;
using Haayaa.Core;
using Haayaa.Core.Bridge;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.IO;
using Microsoft.Web.WebView2.Core;

namespace Haayaa.Host.Widgets;

/// <summary>Services partagés par tous les hôtes de widgets.</summary>
public sealed class WidgetHostServices
{
    public required WebViewEnvironmentProvider Environments { get; init; }

    public required WidgetResourceServer Resources { get; init; }

    public required RuntimeScript Runtime { get; init; }

    public required BridgeRouter Router { get; init; }

    /// <summary>(identifiant du widget, permission) → accordée par l'utilisateur ?</summary>
    public required Func<string, string, bool> IsPermissionGranted { get; init; }

    /// <summary>Construit l'état poussé au widget (thème, fond, mode édition…).</summary>
    public required Func<WidgetHost, JsonObject> BuildState { get; init; }

    /// <summary>Outils de développement autorisés (réglage « mode développeur »).</summary>
    public Func<bool> DevToolsEnabled { get; init; } = () => false;

    /// <summary>Économie de mémoire des widgets (niveau mémoire « bas » de WebView2).</summary>
    public Func<bool> MemorySaver { get; init; } = () => false;

    /// <summary>Complète le menu contextuel d'un widget.</summary>
    public Action<WidgetHost, CoreWebView2ContextMenuRequestedEventArgs, CoreWebView2Environment>? ContextMenu { get; init; }
}

/// <summary>
/// Script injecté dans chaque widget avant ses propres scripts : il définit <c>window.app</c>.
/// Le modèle est lu depuis Runtime/app-runtime.js ; l'état initial y est inséré en JSON.
/// </summary>
public sealed class RuntimeScript
{
    private const string Placeholder = "/*__HAAYAA_INIT__*/null";
    private readonly string _template;

    public RuntimeScript(string runtimeDir)
    {
        var path = Path.Combine(runtimeDir, "app-runtime.js");
        _template = File.Exists(path) ? File.ReadAllText(path) : "/* app-runtime.js introuvable */";
        if (!_template.Contains(Placeholder, StringComparison.Ordinal))
        {
            Log.Warn("[runtime] app-runtime.js ne contient pas le marqueur d'état initial");
        }
    }

    public string Build(JsonObject initialState)
    {
        var json = initialState.ToJsonString(JsonDefaults.Messages)
            .Replace("</", "<\\/", StringComparison.Ordinal); // par prudence si le script était un jour intégré en ligne
        return _template.Replace(Placeholder, json, StringComparison.Ordinal);
    }

    public static string AppVersion => AppInfo.Version;
}
