using System.Diagnostics;
using System.Windows.Automation;

namespace Haayaa.TrayMenuCheck;

/// <summary>
/// Clic droit sur l'icône de Haayaa dans la barre des tâches de Windows : le menu doit s'ouvrir aussitôt, puis rester
/// ouvert jusqu'à ce que l'utilisateur choisisse une entrée, appuie sur Échap ou clique ailleurs.
/// Code de sortie : 0 si tout va bien, 1 si un essai échoue, 2 si l'essai ne peut pas avoir lieu.
/// </summary>
internal static class Program
{
    private const int OpensWithinMs = 500;
    private const int StaysOpenMs = 2000;
    private const int MaxAttempts = 3;

    private static readonly List<string> Failures = [];
    private static readonly List<long> Openings = [];
    private static int _count;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Console.WriteLine("Cet essai prend la souris, le clavier et le premier plan : il ne se lance que sur les machines de GitHub.");
            return 2;
        }

        if (args.Length != 1 || !File.Exists(args[0]))
        {
            Console.WriteLine("Usage : Haayaa.TrayMenuCheck <chemin de Haayaa.exe>");
            return 2;
        }

        Native.UsePhysicalPixels();
        Console.WriteLine($"Windows {Environment.OSVersion.Version}, écran {Native.GetSystemMetrics(0)}×{Native.GetSystemMetrics(1)}, " +
                          $"au premier plan : {Native.Describe(Native.GetForegroundWindow())}");
        try
        {
            using var other = new OtherApp();
            using (var app = new HaayaaApp(args[0], dock: false))
            using (var timeline = new Timeline(app.Id))
            {
                HiddenIconTrials(app, other, timeline);
            }

            using (var app = new HaayaaApp(args[0], dock: true))
            using (var timeline = new Timeline(app.Id))
            {
                ClickElsewhereTrials("Dock affiché, icônes cachées", 2, app, other, timeline, hidden: true);
            }

            if (!HaayaaApp.Promote(args[0], promoted: true))
            {
                throw new InvalidOperationException("icône de Haayaa absente des réglages de Windows");
            }

            using (var app = new HaayaaApp(args[0], dock: false))
            using (var timeline = new Timeline(app.Id))
            {
                ClickElsewhereTrials("Icône dans la barre des tâches", 2, app, other, timeline, hidden: false);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex);
            Console.WriteLine("Fenêtres visibles, de l'avant vers l'arrière :");
            foreach (var h in Native.VisibleWindows())
            {
                Native.GetWindowRect(h, out var r);
                Console.WriteLine($"  {Native.Describe(h)}, {r}");
            }

            return 2;
        }

        CheckOpenings();
        Console.WriteLine();
        Console.WriteLine($"{_count - Failures.Count} essais réussis sur {_count}");
        Failures.ForEach(Console.WriteLine);
        return Failures.Count == 0 ? 0 : 1;
    }

    private static void HiddenIconTrials(HaayaaApp app, OtherApp other, Timeline timeline)
    {
        ClickElsewhereTrials("Icônes cachées", 3, app, other, timeline, hidden: true);

        Trial("Icônes cachées, Échap", timeline, () =>
            OpenThenDismiss(app, timeline, RightClickIcon(other, timeline, hidden: true), () => Native.Press(Native.VK_ESCAPE)));

        Trial("Icônes cachées, « Réglages… » choisi au clavier", timeline, () =>
            OpenThenDismiss(app, timeline, RightClickIcon(other, timeline, hidden: true), () =>
            {
                for (var i = 0; i < 15 && FocusedName() != "Réglages…"; i++)
                {
                    Native.Press(Native.VK_DOWN);
                }

                timeline.Note($"sélection : {FocusedName()}");
                Native.Press(Native.VK_RETURN);
            }) ?? SettingsInFront(app, timeline));
        CloseSettings(app);

        Trial("Icônes cachées, « Réglages… » choisi à la souris", timeline, () =>
            OpenThenDismiss(app, timeline, RightClickIcon(other, timeline, hidden: true), () =>
            {
                var item = Taskbar.Items(app.Menu, ControlType.MenuItem).First(m => m.Name == "Réglages…");
                Native.Click(item.X, item.Y);
            }) ?? SettingsInFront(app, timeline));

        // Réglages restés ouverts : Haayaa a déjà le premier plan et le clavier quand le menu s'ouvre.
        Trial("Haayaa déjà au premier plan, clic dans les réglages", timeline, () =>
        {
            if (!Native.GetWindowRect(app.SettingsWindow, out var r))
            {
                return "les réglages ne sont pas ouverts";
            }

            void ClickTitleBar()
            {
                Native.Click(r.Left + (r.Width / 2), r.Top + 14);
                Thread.Sleep(400);
            }

            ClickTitleBar();
            timeline.Watch();
            return OpenThenDismiss(app, timeline, app.RequestMenu, ClickTitleBar);
        });
        CloseSettings(app);
    }

    private static void ClickElsewhereTrials(string name, int count, HaayaaApp app, OtherApp other, Timeline timeline, bool hidden)
    {
        for (var i = 1; i <= count; i++)
        {
            Trial($"{name}, clic ailleurs ({i})", timeline, () =>
                OpenThenDismiss(app, timeline, RightClickIcon(other, timeline, hidden), other.Click));
        }
    }

    /// <summary>Clic droit sur l'icône, une autre application étant au premier plan.</summary>
    private static Action RightClickIcon(OtherApp other, Timeline timeline, bool hidden) => () =>
    {
        other.Uncover();
        other.Click();
        timeline.Watch();
        var (x, y) = Taskbar.FindIcon(hidden);
        Native.Click(x, y, right: true);
    };

    /// <summary>Ouvre le menu, vérifie qu'il reste ouvert, puis qu'il se ferme. Renvoie ce qui n'a pas marché.</summary>
    private static string? OpenThenDismiss(HaayaaApp app, Timeline timeline, Action open, Action dismiss)
    {
        open();
        timeline.Note("menu demandé");
        var opening = Stopwatch.StartNew();
        var menu = IntPtr.Zero;
        if (!WaitUntil(() => (menu = app.Menu) != IntPtr.Zero, 10000))
        {
            return "le menu ne s'est pas ouvert";
        }

        Openings.Add(opening.ElapsedMilliseconds);
        timeline.MenuOpened(menu);
        if (WaitUntil(() => app.Menu == IntPtr.Zero, StaysOpenMs))
        {
            return "le menu s'est refermé tout seul";
        }

        timeline.Note($"menu toujours ouvert, premier plan : {Native.Describe(Native.GetForegroundWindow())}");
        dismiss();
        return WaitUntil(() => app.Menu == IntPtr.Zero, 5000) ? null : "le menu ne s'est pas fermé";
    }

    /// <summary>
    /// Le menu doit suivre le clic. Jugé sur la médiane des essais, qui écarte un ralentissement passager de la machine,
    /// mais pas un retard qui revient à chaque clic.
    /// </summary>
    private static void CheckOpenings()
    {
        if (Openings.Count == 0)
        {
            return;
        }

        _count++;
        var median = Openings.Order().ElementAt(Openings.Count / 2);
        var result = $"Ouverture du menu en {median} ms (médiane), {Openings.Max()} ms au plus";
        Console.WriteLine($"{(median <= OpensWithinMs ? "OK    " : "ÉCHEC ")} {result}");
        if (median > OpensWithinMs)
        {
            Failures.Add($"ÉCHEC {result} : attendu en moins de {OpensWithinMs} ms");
        }
    }

    private static string? SettingsInFront(HaayaaApp app, Timeline timeline)
    {
        if (!WaitUntil(() => app.SettingsWindow != IntPtr.Zero && Native.GetForegroundWindow() == app.SettingsWindow, 8000))
        {
            return app.SettingsWindow == IntPtr.Zero ? "les réglages ne se sont pas ouverts" : "les réglages ne sont pas au premier plan";
        }

        timeline.Note("réglages au premier plan");
        return null;
    }

    private static void CloseSettings(HaayaaApp app)
    {
        Native.PostMessage(app.SettingsWindow, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        WaitUntil(() => app.SettingsWindow == IntPtr.Zero, 3000);
    }

    /// <summary>
    /// Fait un essai et note le résultat. Un échec survenu alors qu'un autre programme passait au premier plan ne prouve
    /// rien (le menu se ferme à bon droit) : l'essai est refait.
    /// </summary>
    private static void Trial(string name, Timeline timeline, Func<string?> trial)
    {
        _count++;
        for (var attempt = 1; ; attempt++)
        {
            timeline.Restart();
            string? error;
            try
            {
                error = trial();
            }
            catch (InvalidOperationException ex) when (timeline.Intruder is not null && attempt < MaxAttempts)
            {
                error = ex.Message; // icône introuvable : l'autre programme a refermé les icônes cachées
            }

            Thread.Sleep(400);
            timeline.Note($"premier plan à la fin : {Native.Describe(Native.GetForegroundWindow())}" +
                          (Taskbar.Overflow != IntPtr.Zero ? ", icônes cachées encore affichées" : string.Empty));
            var retry = error is not null && timeline.Intruder is not null && attempt < MaxAttempts;
            var result = error is null ? "OK    " : retry ? "REPRIS" : "ÉCHEC ";
            Console.WriteLine($"::group::{result} {name}{(error is null ? string.Empty : " : " + error)}" +
                              (retry ? $", {timeline.Intruder} étant passé au premier plan" : string.Empty));
            timeline.Print();
            Console.WriteLine("::endgroup::");
            Taskbar.CloseOverflow();
            if (retry)
            {
                continue;
            }

            if (error is not null)
            {
                Failures.Add($"ÉCHEC {name} : {error}");
            }

            return;
        }
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var wait = Stopwatch.StartNew();
        while (wait.ElapsedMilliseconds < timeoutMs)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(10);
        }

        return condition();
    }

    /// <summary>Nom de l'élément qui a le clavier.</summary>
    private static string FocusedName()
    {
        try
        {
            return AutomationElement.FocusedElement?.Current.Name ?? string.Empty;
        }
        catch (ElementNotAvailableException)
        {
            return string.Empty;
        }
    }
}
