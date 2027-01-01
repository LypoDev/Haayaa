using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.IO;
using Haayaa.Core.Layout;
using Haayaa.Core.Widgets;
using Haayaa.Host.Desktop;
using Haayaa.Host.Widgets;

namespace Haayaa.Host.Diagnostics;

/// <summary>
/// Tests fonctionnels des widgets intégrés (Haayaa.exe --widget-tests) : chaque widget est chargé dans son propre
/// WebView2, puis un scénario (Runtime/diagnostics/scenarios/&lt;dossier&gt;.js) y simule l'utilisateur (clics, saisie)
/// et vérifie l'affichage et l'enregistrement des données. Le dossier de données est isolé ; code de sortie 0 si
/// toutes les vérifications réussissent.
/// </summary>
public sealed class WidgetScenarioTests
{
    private const string ScenarioPlaceholder = "/*SCENARIO*/";

    /// <summary>Harnais injecté dans le widget : outils de test (attente, clic, saisie, vérification) et collecte des résultats.</summary>
    private const string Harness = """
        (() => {
          if (window.__haayaaTest && window.__haayaaTest.running) return 'busy';
          const state = window.__haayaaTest = { running: true, done: false, results: [] };
          const results = state.results;
          const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
          const el = (target) => {
            const e = typeof target === 'string' ? document.querySelector(target) : target;
            if (!e) throw new Error('élément introuvable : ' + target);
            return e;
          };
          const onError = (e) => results.push({ name: 'erreur JavaScript', ok: false, detail: String((e.error && e.error.stack) || e.message || e.reason || e).slice(0, 400) });
          window.addEventListener('error', onError);
          window.addEventListener('unhandledrejection', (e) => onError({ message: String(e.reason && (e.reason.stack || e.reason.message) || e.reason) }));
          const t = {
            $: (s) => document.querySelector(s),
            $$: (s) => Array.from(document.querySelectorAll(s)),
            sleep,
            text: (s) => ((document.querySelector(s) || {}).textContent || '').trim(),
            async until(fn, label, timeout = 5000) {
              const start = performance.now();
              let last = null;
              while (performance.now() - start < timeout) {
                try { const v = await fn(); if (v) return v; } catch (e) { last = e; }
                await sleep(60);
              }
              throw new Error('délai dépassé : ' + label + (last ? ' (' + last.message + ')' : ''));
            },
            check(name, ok, detail) {
              results.push({ name, ok: !!ok, detail: detail == null ? null : String(detail).slice(0, 300) });
              return !!ok;
            },
            note(name, detail) { results.push({ name, ok: true, note: true, detail: detail == null ? null : String(detail).slice(0, 300) }); },
            click(target) { const e = el(target); e.click(); return e; },
            input(target, value) {
              const e = el(target);
              e.focus();
              e.value = value;
              e.dispatchEvent(new Event('input', { bubbles: true }));
              return e;
            },
            key(target, key, options) { el(target).dispatchEvent(new KeyboardEvent('keydown', Object.assign({ key, bubbles: true, cancelable: true }, options))); },
            visible(target) {
              const e = typeof target === 'string' ? document.querySelector(target) : target;
              if (!e) return false;
              const r = e.getBoundingClientRect();
              const cs = getComputedStyle(e);
              return r.width > 0 && r.height > 0 && cs.visibility !== 'hidden' && cs.display !== 'none' && !e.closest('.hidden');
            },
          };
          const scenario = /*SCENARIO*/;
          Promise.resolve()
            .then(() => scenario(t))
            .then(async () => {
              // Régression : aucun contenu ne doit rester décalé (défilement provoqué par un focus, par exemple).
              await sleep(400);
              const card = document.querySelector('.card');
              const scrolled = (card ? card.scrollTop + card.scrollLeft : 0) + document.scrollingElement.scrollTop + document.scrollingElement.scrollLeft;
              t.check('contenu non décalé', scrolled === 0, scrolled ? 'défilement de ' + scrolled + ' px' : null);
            })
            .catch((e) => results.push({ name: 'exception', ok: false, detail: String((e && e.stack) || e).slice(0, 600) }))
            .finally(() => { state.running = false; state.done = true; });
          return 'started';
        })();
        """;

    private readonly AppHost _app;
    private readonly string? _capturePath;

    public WidgetScenarioTests(AppHost app, string? capturePath)
    {
        _app = app;
        _capturePath = capturePath;
    }

    public async Task<int> RunAsync(MonitorHost host)
    {
        // Widgets souvent recouverts par des fenêtres : sans cela, Chromium ralentirait leurs minuteries.
        _app.WidgetServices!.Environments.AdditionalArguments.AddRange(new[]
        {
            "--disable-features=CalculateNativeWinOcclusion",
            "--disable-background-timer-throttling",
            "--disable-renderer-backgrounding",
        });

        await ImportTestCalendarAsync();

        var scenariosDir = Path.Combine(_app.Paths.RuntimeDir, "diagnostics", "scenarios");
        var packages = _app.Catalog.Packages
            .Where(p => p.IsBuiltIn && File.Exists(ScenarioPath(scenariosDir, p)))
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .ToList();
        var missing = _app.Catalog.Packages.Where(p => p.IsBuiltIn && !packages.Contains(p)).Select(p => p.Id).ToList();
        Log.Info($"[tests widgets] {packages.Count} scénario(s) : {string.Join(", ", packages.Select(p => p.Id))}" +
                 (missing.Count > 0 ? $" — sans scénario : {string.Join(", ", missing)}" : string.Empty));

        var runs = new List<Run>();
        double x = 40, y = 40, rowHeight = 0;
        foreach (var package in packages)
        {
            // Toutes les permissions demandées sont accordées (dossier de données isolé).
            _app.Permissions.SetDecisions(package.Id, package.Manifest.Permissions.Distinct().ToDictionary(p => p, _ => true));
            var size = package.Manifest.DefaultSize;
            if (x + size.Width > host.Monitor.WidthDip - 40)
            {
                x = 40;
                y += rowHeight + 24;
                rowHeight = 0;
            }

            var placement = new WidgetPlacement
            {
                InstanceId = "test-" + Path.GetFileName(package.RootPath),
                WidgetId = package.Id,
                X = x,
                Y = y,
                Width = size.Width,
                Height = size.Height,
            };
            x += size.Width + 24;
            rowHeight = Math.Max(rowHeight, size.Height);
            _app.Storage.Clear(placement.InstanceId); // rien d'un passage précédent

            var widget = new WidgetHost(_app.WidgetServices!, package, placement, host);
            var run = new Run(package, widget, File.ReadAllText(ScenarioPath(scenariosDir, package)));
            runs.Add(run);
            _ = widget.StartAsync();
        }

        // Les scénarios s'exécutent en parallèle (un WebView2 par widget).
        await Task.WhenAll(runs.Select(RunScenarioAsync));

        if (_capturePath is not null)
        {
            _app.CaptureDesktop(_capturePath);
        }

        if (_app.Options.CaptureWidgetsDir is { } captureDir)
        {
            await CaptureWidgetsAsync(runs, captureDir);
        }

        foreach (var run in runs)
        {
            run.Widget.Dispose();
        }

        var gallery = await RunGalleryAsync(host);
        var total = runs.Sum(r => r.Checks.Count(c => !c.Note)) + gallery.Count;
        var failed = runs.Sum(r => r.Checks.Count(c => !c.Ok)) + gallery.Count(c => !c.Ok);
        foreach (var run in runs)
        {
            var bad = run.Checks.Where(c => !c.Ok).ToList();
            var count = run.Checks.Count(c => !c.Note);
            Log.Info($"[tests widgets] {(bad.Count == 0 ? "OK   " : "ÉCHEC")} {run.Package.Id} : {count - bad.Count}/{count} vérification(s) en {run.Elapsed.TotalSeconds:0.0} s");
            foreach (var c in run.Checks.Where(c => !c.Ok || c.Note))
            {
                Log.Info($"[tests widgets]        {(c.Ok ? "•" : "✗")} {c.Name}{(c.Detail is null ? string.Empty : " — " + c.Detail)}");
            }
        }

        var ok = failed == 0 && runs.Count > 0;
        Log.Info(ok
            ? $"[tests widgets] RÉUSSI : {total} vérification(s) sur {runs.Count} widget(s)"
            : $"[tests widgets] ÉCHEC : {failed} vérification(s) en échec sur {total}");
        WriteReport(runs, ok);
        return ok ? 0 : 1;
    }

    private async Task<List<Check>> RunGalleryAsync(MonitorHost host)
    {
        var checks = new List<Check>();
        var watch = Stopwatch.StartNew();
        try
        {
            await new GalleryUpdateTest(_app, (name, ok, detail) => checks.Add(new Check(name, ok, false, detail))).RunAsync(host);
        }
        catch (Exception ex)
        {
            Log.Error("[tests widgets] essai de la galerie interrompu", ex);
            checks.Add(new Check("exception", false, false, ex.Message));
        }

        var bad = checks.Where(c => !c.Ok).ToList();
        Log.Info($"[tests widgets] {(bad.Count == 0 ? "OK   " : "ÉCHEC")} galerie : {checks.Count - bad.Count}/{checks.Count} vérification(s) en {watch.Elapsed.TotalSeconds:0.0} s");
        foreach (var c in bad)
        {
            Log.Info($"[tests widgets]        ✗ {c.Name}{(c.Detail is null ? string.Empty : " — " + c.Detail)}");
        }

        return checks;
    }

    /// <summary>Scénario d'un widget intégré, ou d'un widget de la galerie (sous-dossier « gallery », versions de développement).</summary>
    private static string ScenarioPath(string dir, WidgetPackage p)
    {
        var name = Path.GetFileName(p.RootPath) + ".js";
        var builtIn = Path.Combine(dir, name);
        return File.Exists(builtIn) ? builtIn : Path.Combine(dir, "gallery", name);
    }

    /// <summary>Poses supplémentaires capturées après le scénario (dossier du widget → nom, script).</summary>
    private static readonly Dictionary<string, (string Name, string Script)[]> s_poses = new(StringComparer.Ordinal)
    {
        ["hue"] = new[] { ("synchro", "document.querySelector('#modes [data-mode=\"music\"]').click(); 'ok'") },
        ["calendar"] = new[]
        {
            ("jour", "document.querySelector('#month').click(); setTimeout(() => { document.querySelector('#grid .day.today').click(); " +
                     "document.querySelector('#footer').click(); }, 300); 'ok'"),
        },
    };

    /// <summary>
    /// Rendu de chaque widget (--capture-widgets) : contenu de son WebView2 seul, avec les données d'essai du dossier
    /// isolé ; ni le bureau ni les autres fenêtres.
    /// </summary>
    private static async Task CaptureWidgetsAsync(IEnumerable<Run> runs, string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var run in runs)
        {
            if (run.Widget.CoreWebView2 is not { } web)
            {
                continue;
            }

            var name = Path.GetFileName(run.Package.RootPath);
            await CaptureAsync(web, Path.Combine(directory, name + ".png"));
            foreach (var (pose, script) in s_poses.GetValueOrDefault(name, Array.Empty<(string, string)>()))
            {
                await web.ExecuteScriptAsync(script);
                await Task.Delay(1200);
                await CaptureAsync(web, Path.Combine(directory, $"{name}-{pose}.png"));
            }
        }
    }

    private static async Task CaptureAsync(Microsoft.Web.WebView2.Core.CoreWebView2 web, string path)
    {
        try
        {
            await using (var file = File.Create(path))
            {
                await web.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, file);
            }

            Log.Info($"[tests widgets] rendu enregistré : {Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            Log.Warn($"[tests widgets] rendu impossible : {Path.GetFileName(path)}", ex);
        }
    }

    /// <summary>
    /// Agenda de test (dossier de données isolé) : trois événements aujourd'hui, dont un hebdomadaire, que le scénario
    /// du calendrier retrouve dans la grille et dans la liste du jour.
    /// </summary>
    private async Task ImportTestCalendarAsync()
    {
        var today = DateTime.Today;
        string Day(DateTime d) => d.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var ics = string.Join("\r\n",
            "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//Haayaa//Tests//FR", "X-WR-CALNAME:Agenda de test",
            "BEGIN:VEVENT", "UID:test-1", "SUMMARY:Réunion de test", "LOCATION:Salle 1",
            $"DTSTART:{Day(today)}T100000", $"DTEND:{Day(today)}T110000", "END:VEVENT",
            "BEGIN:VEVENT", "UID:test-2", "SUMMARY:Journée de test",
            $"DTSTART;VALUE=DATE:{Day(today)}", $"DTEND;VALUE=DATE:{Day(today.AddDays(1))}", "END:VEVENT",
            "BEGIN:VEVENT", "UID:test-3", "SUMMARY:Hebdo de test",
            $"DTSTART:{Day(today)}T080000", "DURATION:PT30M", "RRULE:FREQ=WEEKLY;COUNT=3", "END:VEVENT",
            "END:VCALENDAR", string.Empty);
        // Agendas d'essai laissés par un passage précédent (tests, rendu) : retirés. Les autres ne sont pas touchés.
        foreach (var old in _app.Calendars.Sources.Where(s => s.Name is "Agenda de test" or "Agenda d'exemple"))
        {
            _app.Calendars.Remove(old.Id);
        }

        var path = Path.Combine(_app.Paths.CacheDir, "agenda-de-test.ics");
        try
        {
            await File.WriteAllTextAsync(path, ics);
            var source = await _app.Calendars.ImportAsync(path);
            Log.Info($"[tests widgets] agenda de test importé ({source.Id})");
        }
        catch (Exception ex)
        {
            Log.Warn("[tests widgets] agenda de test non importé", ex);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private async Task RunScenarioAsync(Run run)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            // Chargement du widget.
            var deadline = DateTime.UtcNow.AddSeconds(40);
            while (run.Widget.State is WidgetHostState.Created or WidgetHostState.Loading && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
            }

            if (run.Widget.State != WidgetHostState.Ready || run.Widget.CoreWebView2 is not { } web)
            {
                run.Fail("chargement du widget", $"état {run.Widget.State} {run.Widget.LastError}");
                return;
            }

            var script = Harness.Replace(ScenarioPlaceholder, "(\n" + run.Script + "\n)", StringComparison.Ordinal);
            var started = await web.ExecuteScriptAsync(script);
            if (!started.Contains("started", StringComparison.Ordinal))
            {
                run.Fail("démarrage du scénario", started);
                return;
            }

            // Attente du résultat (le scénario est asynchrone).
            deadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(250);
                var raw = await web.ExecuteScriptAsync("JSON.stringify(window.__haayaaTest || null)");
                var json = JsonSerializer.Deserialize<string>(raw);
                if (json is null || json == "null")
                {
                    continue;
                }

                var state = JsonNode.Parse(json);
                if (state?["done"]?.GetValue<bool>() != true)
                {
                    continue;
                }

                foreach (var r in state["results"]?.AsArray() ?? new JsonArray())
                {
                    run.Checks.Add(new Check(
                        r?["name"]?.GetValue<string>() ?? "?",
                        r?["ok"]?.GetValue<bool>() == true,
                        r?["note"]?.GetValue<bool>() == true,
                        r?["detail"]?.GetValue<string>()));
                }

                if (run.Checks.Count == 0)
                {
                    run.Fail("scénario", "aucune vérification effectuée");
                }

                return;
            }

            run.Fail("scénario", "délai dépassé (60 s)");
        }
        catch (Exception ex)
        {
            run.Fail("exécution du scénario", ex.Message);
        }
        finally
        {
            run.Elapsed = watch.Elapsed;
        }
    }

    private void WriteReport(IReadOnlyList<Run> runs, bool ok)
    {
        var report = new
        {
            ok,
            date = DateTimeOffset.Now,
            widgets = runs.Select(r => new
            {
                id = r.Package.Id,
                ok = r.Checks.All(c => c.Ok),
                seconds = Math.Round(r.Elapsed.TotalSeconds, 2),
                checks = r.Checks.Select(c => new { name = c.Name, ok = c.Ok, note = c.Note, detail = c.Detail }),
            }),
        };
        var path = Path.Combine(_app.Paths.LogsDir, "widget-tests-result.json");
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(report, JsonDefaults.Files));
        Log.Info($"[tests widgets] rapport détaillé : {path}");
    }

    private sealed record Check(string Name, bool Ok, bool Note, string? Detail);

    private sealed class Run
    {
        public Run(WidgetPackage package, WidgetHost widget, string script)
        {
            Package = package;
            Widget = widget;
            Script = script;
        }

        public WidgetPackage Package { get; }

        public WidgetHost Widget { get; }

        public string Script { get; }

        public List<Check> Checks { get; } = new();

        public TimeSpan Elapsed { get; set; }

        public void Fail(string name, string? detail) => Checks.Add(new Check(name, false, false, detail));
    }
}
