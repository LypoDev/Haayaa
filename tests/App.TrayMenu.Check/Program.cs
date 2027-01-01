using System.Diagnostics;
using System.Windows.Automation;

namespace Haayaa.TrayMenuCheck;

/// <summary>
/// Clic droit sur l'icône de Haayaa dans la barre des tâches de Windows : le menu doit s'ouvrir aussitôt, puis rester
/// ouvert jusqu'à ce que l'utilisateur choisisse une entrée, appuie sur Échap ou clique ailleurs. Mêmes exigences pour les
/// menus et les panneaux du dock (<see cref="DockTrials"/>). La galerie de widgets a ses propres essais (<see cref="GalleryTrials"/>).
/// Code de sortie : 0 si tout va bien, 1 si un essai échoue, 2 si l'essai ne peut pas avoir lieu.
/// </summary>
internal static class Program
{
    private const int OpensWithinMs = 500;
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

        if (args is not [("icone" or "dock-fermeture" or "dock-usage" or "galerie") and var subject, var exe] || !File.Exists(exe))
        {
            Console.WriteLine("Usage : Haayaa.TrayMenuCheck icone|dock-fermeture|dock-usage|galerie <chemin de Haayaa.exe>");
            return 2;
        }

        Native.UsePhysicalPixels();
        Console.WriteLine($"Windows {Environment.OSVersion.Version}, écran {Native.GetSystemMetrics(0)}×{Native.GetSystemMetrics(1)}, " +
                          $"au premier plan : {Native.Describe(Native.GetForegroundWindow())}");
        try
        {
            using var other = new OtherApp();

            // Menu Démarrer fermé avant de lancer Haayaa, qui le prend parfois pour un plein écran et cache alors le dock.
            other.Uncover();
            other.Click();
            switch (subject)
            {
                case "icone":
                    TrayIconTrials(exe, other);
                    break;
                case "dock-fermeture":
                    DockTrials.RunDismissTrials(exe, other);
                    break;
                case "galerie":
                    other.Minimize();
                    GalleryTrials.Run(exe, "artifacts/gallery"); // préparée par build/gallery.ps1
                    break;
                default:
                    DockTrials.RunUsageTrials(exe, other);
                    break;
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

        if (subject != "galerie")
        {
            CheckOpenings(); // trop peu d'ouvertures pour juger de leur durée dans les essais de la galerie
        }

        Console.WriteLine();
        Console.WriteLine($"{_count - Failures.Count} essais réussis sur {_count}");
        Failures.ForEach(Console.WriteLine);
        return Failures.Count == 0 ? 0 : 1;
    }

    private static void TrayIconTrials(string exe, OtherApp other)
    {
        using (var app = new HaayaaApp(exe))
        using (var timeline = new Timeline(app.Id))
        {
            HiddenIconTrials(app, other, timeline);
        }

        using (var app = new HaayaaApp(exe, dock: new { replaceTaskbar = false }))
        using (var timeline = new Timeline(app.Id))
        {
            ClickElsewhereTrials("Dock affiché, icônes cachées", 2, app, other, timeline, hidden: true);
        }

        if (!HaayaaApp.Promote(exe, promoted: true))
        {
            throw new InvalidOperationException("icône de Haayaa absente des réglages de Windows");
        }

        using (var app = new HaayaaApp(exe))
        using (var timeline = new Timeline(app.Id))
        {
            ClickElsewhereTrials("Icône dans la barre des tâches", 2, app, other, timeline, hidden: false);
        }
    }

    private static void HiddenIconTrials(HaayaaApp app, OtherApp other, Timeline timeline)
    {
        ClickElsewhereTrials("Icônes cachées", 3, app, other, timeline, hidden: true);

        Trial("Icônes cachées, Échap", timeline, () =>
            OpenThenDismiss(app, timeline, RightClickIcon(other, hidden: true), () => Native.Press(Native.VK_ESCAPE)));

        Trial("Icônes cachées, « Réglages… » choisi au clavier", timeline, () =>
            OpenThenDismiss(app, timeline, RightClickIcon(other, hidden: true), () => ChooseByKeyboard(app, timeline, "Réglages…"))
            ?? SettingsInFront(app, timeline));
        CloseSettings(app);

        Trial("Icônes cachées, « Réglages… » choisi à la souris", timeline, () =>
            OpenThenDismiss(app, timeline, RightClickIcon(other, hidden: true), () => Choose(app, "Réglages…"))
            ?? SettingsInFront(app, timeline));

        // Réglages restés ouverts : Haayaa a déjà le premier plan et le clavier quand le menu s'ouvre.
        Trial("Haayaa déjà au premier plan, clic dans les réglages", timeline, () =>
        {
            ClickTitleBar(app.SettingsWindow);
            return OpenThenDismiss(app, timeline, app.RequestMenu, () => ClickTitleBar(app.SettingsWindow));
        });
        CloseSettings(app);
    }

    private static void ClickElsewhereTrials(string name, int count, HaayaaApp app, OtherApp other, Timeline timeline, bool hidden)
    {
        for (var i = 1; i <= count; i++)
        {
            Trial($"{name}, clic ailleurs ({i})", timeline, () =>
                OpenThenDismiss(app, timeline, RightClickIcon(other, hidden), other.Click));
        }
    }

    /// <summary>Clic droit sur l'icône, une autre application étant au premier plan.</summary>
    private static Action RightClickIcon(OtherApp other, bool hidden) => () =>
    {
        other.Uncover();
        other.Click();
        var (x, y) = Taskbar.FindIcon(hidden);
        Native.Click(x, y, right: true);
    };

    /// <summary>Ouvre le menu, vérifie qu'il reste ouvert, puis qu'il se ferme. Renvoie ce qui n'a pas marché.</summary>
    public static string? OpenThenDismiss(HaayaaApp app, Timeline timeline, Action open, Action dismiss, int staysOpenMs = 2000)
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
        if (WaitUntil(() => app.Menu == IntPtr.Zero, staysOpenMs))
        {
            return "le menu s'est refermé tout seul";
        }

        timeline.Note($"menu toujours ouvert, premier plan : {Native.Describe(Native.GetForegroundWindow())}");
        timeline.MenuClosing();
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

    /// <summary>Choisit une entrée du menu ouvert à la souris.</summary>
    public static void Choose(HaayaaApp app, string name)
    {
        var item = Taskbar.Items(app.Menu, ControlType.MenuItem).FirstOrDefault(i => i.Name == name);
        if (item.Name is null)
        {
            throw new InvalidOperationException($"entrée « {name} » introuvable dans le menu");
        }

        Native.Click(item.X, item.Y);
    }

    /// <summary>Choisit une entrée du menu ouvert avec les flèches et Entrée. Le menu reste ouvert s'il n'a pas le clavier.</summary>
    public static void ChooseByKeyboard(HaayaaApp app, Timeline timeline, string name)
    {
        for (var i = 0; i < 15 && Taskbar.Selection(app.Menu) != name; i++)
        {
            Native.Press(Native.VK_DOWN);
        }

        timeline.Note($"sélection : {Taskbar.Selection(app.Menu)}");
        if (Taskbar.Selection(app.Menu) == name)
        {
            Native.Press(Native.VK_RETURN);
        }
    }

    public static string? SettingsInFront(HaayaaApp app, Timeline timeline)
    {
        if (!WaitUntil(() => app.SettingsWindow != IntPtr.Zero && Native.GetForegroundWindow() == app.SettingsWindow, 8000))
        {
            return app.SettingsWindow == IntPtr.Zero ? "les réglages ne se sont pas ouverts" : "les réglages ne sont pas au premier plan";
        }

        timeline.Note("réglages au premier plan");
        return null;
    }

    public static void CloseSettings(HaayaaApp app)
    {
        Native.PostMessage(app.SettingsWindow, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        WaitUntil(() => app.SettingsWindow == IntPtr.Zero, 3000);
    }

    public static void ClickTitleBar(IntPtr window)
    {
        if (!Native.GetWindowRect(window, out var r))
        {
            throw new InvalidOperationException("les réglages ne sont pas ouverts");
        }

        Native.Click(r.Left + (r.Width / 2), r.Top + 14);
        Thread.Sleep(400);
    }

    /// <summary>
    /// Fait un essai et note le résultat. Un échec survenu alors qu'un autre programme passait au premier plan ne prouve
    /// rien (le menu se ferme à bon droit, l'application active ne l'est plus) : l'essai est refait. Un vrai défaut, lui,
    /// revient à chaque fois.
    /// </summary>
    public static void Trial(string name, Timeline timeline, Func<string?> trial)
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
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ElementNotAvailableException)
            {
                error = ex.Message; // icône ou entrée introuvable, menu déjà fermé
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

    public static bool WaitUntil(Func<bool> condition, int timeoutMs)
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
}
