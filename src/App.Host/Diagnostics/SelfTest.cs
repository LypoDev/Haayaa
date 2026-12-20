using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using Haayaa.Core.Bridge;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.IO;
using Haayaa.Core.Layout;
using Haayaa.Core.Permissions;
using Haayaa.Core.Widgets;
using Haayaa.Host.Desktop;
using Haayaa.Host.Widgets;

namespace Haayaa.Host.Diagnostics;

/// <summary>
/// Autotest des permissions (Haayaa.exe --selftest) : trois widgets de diagnostic identiques sont chargés avec
/// des permissions différentes et tentent d'accéder au CPU, au stockage, au thème, au réseau et aux fichiers.
/// Le test vérifie notamment qu'un widget sans « system.read » ne peut pas lire le CPU, même en contournant
/// l'API JavaScript. Code de sortie 0 si tout est conforme.
/// </summary>
public sealed class SelfTest
{
    private sealed record Case(string Folder, IReadOnlyDictionary<string, bool> Decisions, IReadOnlyDictionary<string, bool> Expected);

    // Attendu : true = l'opération doit réussir, false = elle doit échouer.
    private static readonly Case[] s_cases =
    {
        new("selftest-none", new Dictionary<string, bool>(), new Dictionary<string, bool>
        {
            ["system.get"] = false, ["system.raw"] = false, ["storage"] = false, ["theme.get"] = false,
            ["fetch"] = false, ["fetch-file"] = false, ["websocket"] = false, ["image"] = false,
        }),
        new("selftest-granted", new Dictionary<string, bool>
        {
            [WidgetPermissions.SystemRead] = true, [WidgetPermissions.Storage] = true, [WidgetPermissions.ThemeRead] = true,
        }, new Dictionary<string, bool>
        {
            ["system.get"] = true, ["system.raw"] = true, ["storage"] = true, ["theme.get"] = true,
            ["fetch"] = false, ["fetch-file"] = false, ["websocket"] = false, ["image"] = false,
        }),
        new("selftest-refused", new Dictionary<string, bool>
        {
            [WidgetPermissions.SystemRead] = false, [WidgetPermissions.Network] = false, [WidgetPermissions.Storage] = false,
        }, new Dictionary<string, bool>
        {
            ["system.get"] = false, ["system.raw"] = false, ["storage"] = false, ["theme.get"] = false,
            ["fetch"] = false, ["fetch-file"] = false, ["websocket"] = false, ["image"] = false,
        }),
    };

    private readonly AppHost _app;
    private readonly Dictionary<string, JsonElement> _reports = new(StringComparer.Ordinal);
    private readonly List<WidgetHost> _widgets = new();
    private readonly TaskCompletionSource<bool> _done = new();
    private readonly List<string> _failures = new();

    public SelfTest(AppHost app)
    {
        _app = app;
    }

    /// <summary>Lance l'autotest sur l'hôte du moniteur principal ; renvoie le code de sortie.</summary>
    public async Task<int> RunAsync(MonitorHost host)
    {
        Log.Info("[autotest] démarrage");
        await CheckRouterAsync();

        var x = 40.0;
        foreach (var c in s_cases)
        {
            var package = WidgetPackage.Load(Path.Combine(_app.Paths.RuntimeDir, "diagnostics", c.Folder), isBuiltIn: false);
            _app.Permissions.SetDecisions(package.Id, c.Decisions);
            var placement = new WidgetPlacement
            {
                InstanceId = "selftest-" + c.Folder["selftest-".Length..],
                WidgetId = package.Id,
                X = x,
                Y = 40,
                Width = package.Manifest.DefaultSize.Width,
                Height = package.Manifest.DefaultSize.Height,
            };
            x += placement.Width + 24;
            var widget = new WidgetHost(_app.WidgetServices!, package, placement, host);
            _widgets.Add(widget);
            _ = widget.StartAsync();
        }

        var timeout = Task.Delay(TimeSpan.FromSeconds(45));
        var finished = await Task.WhenAny(_done.Task, timeout);
        if (finished == timeout)
        {
            foreach (var c in s_cases.Where(c => !_reports.ContainsKey("haayaa.diagnostics." + c.Folder)))
            {
                _failures.Add($"{c.Folder} : aucun rapport reçu (délai dépassé)");
            }
        }

        Evaluate();
        foreach (var w in _widgets)
        {
            w.Dispose();
        }

        var ok = _failures.Count == 0;
        Log.Info(ok ? "[autotest] RÉUSSI : toutes les vérifications sont conformes"
                    : "[autotest] ÉCHEC :\n  - " + string.Join("\n  - ", _failures));
        WriteReport(ok);
        return ok ? 0 : 1;
    }

    /// <summary>Rapport reçu d'un widget de diagnostic.</summary>
    public void OnReport(WidgetHost widget, JsonElement parameters)
    {
        _reports[widget.WidgetId] = parameters.Clone();
        Log.Info($"[autotest] rapport de {widget.WidgetId} : {parameters.GetRawText()}");
        if (_reports.Count >= s_cases.Length)
        {
            Dispatcher.CurrentDispatcher.BeginInvoke(() => _done.TrySetResult(true));
        }
    }

    private void Evaluate()
    {
        foreach (var c in s_cases)
        {
            var id = "haayaa.diagnostics." + c.Folder;
            if (!_reports.TryGetValue(id, out var report))
            {
                continue;
            }

            if (!report.TryGetProperty("results", out var results))
            {
                _failures.Add($"{c.Folder} : rapport sans résultats");
                continue;
            }

            foreach (var (test, expected) in c.Expected)
            {
                if (!results.TryGetProperty(test, out var r))
                {
                    _failures.Add($"{c.Folder} / {test} : résultat absent");
                    continue;
                }

                var ok = r.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
                if (ok != expected)
                {
                    _failures.Add($"{c.Folder} / {test} : attendu {(expected ? "succès" : "échec")}, obtenu {(ok ? "succès" : "échec")} ({r.GetRawText()})");
                }
                else if (!expected && test is "system.get" or "system.raw" or "storage" or "theme.get")
                {
                    // Le refus doit venir du contrôle de permission de l'hôte.
                    var code = r.TryGetProperty("code", out var codeEl) ? codeEl.GetString() : null;
                    if (code != BridgeErrors.PermissionDenied)
                    {
                        _failures.Add($"{c.Folder} / {test} : refus attendu « {BridgeErrors.PermissionDenied} », obtenu « {code} »");
                    }
                }
            }

            if (c.Folder == "selftest-granted" && results.TryGetProperty("system.get", out var sys) &&
                sys.TryGetProperty("value", out var value) && !(value.TryGetProperty("cpu", out var cpu) && cpu.ValueKind == JsonValueKind.Number))
            {
                _failures.Add("selftest-granted / system.get : valeur CPU absente");
            }
        }
    }

    /// <summary>Vérification directe du routeur, sans WebView2 : un contexte sans permission est refusé.</summary>
    private async Task CheckRouterAsync()
    {
        var router = _app.Router!;
        var denied = await router.HandleAsync(new FakeContext(granted: false), """{"id":1,"method":"system.get"}""");
        if (denied is null || !denied.Contains(BridgeErrors.PermissionDenied, StringComparison.Ordinal))
        {
            _failures.Add("routeur : system.get sans permission n'a pas été refusé : " + denied);
        }

        var unknown = await router.HandleAsync(new FakeContext(granted: true), """{"id":2,"method":"fs.read","params":{"path":"C:\\"}}""");
        if (unknown is null || !unknown.Contains(BridgeErrors.MethodNotFound, StringComparison.Ordinal))
        {
            _failures.Add("routeur : méthode inexistante non rejetée : " + unknown);
        }

        Log.Info("[autotest] routeur : contrôle des permissions vérifié");
    }

    private void WriteReport(bool ok)
    {
        try
        {
            var report = new JsonObject
            {
                ["ok"] = ok,
                ["date"] = DateTimeOffset.Now.ToString("O"),
                ["failures"] = new JsonArray(_failures.Select(f => (JsonNode?)JsonValue.Create(f)).ToArray()),
                ["reports"] = new JsonObject(_reports.Select(r => new KeyValuePair<string, JsonNode?>(r.Key, JsonNode.Parse(r.Value.GetRawText())))),
            };
            var path = Path.Combine(_app.Paths.LogsDir, "selftest-result.json");
            AtomicFile.WriteAllText(path, report.ToJsonString(JsonDefaults.Files));
            Log.Info($"[autotest] rapport détaillé : {path}");
        }
        catch (Exception ex)
        {
            Log.Warn("[autotest] écriture du rapport impossible", ex);
        }
    }

    private sealed class FakeContext : IBridgeContext
    {
        private readonly bool _granted;

        public FakeContext(bool granted)
        {
            _granted = granted;
        }

        public string InstanceId => "selftest-router";

        public string WidgetId => "haayaa.diagnostics.router";

        public bool HasPermission(string permission) => _granted;

        public void PostEvent(string name, object? data)
        {
        }
    }
}
