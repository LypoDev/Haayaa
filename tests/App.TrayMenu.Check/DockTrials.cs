using System.Windows.Automation;

namespace Haayaa.TrayMenuCheck;

/// <summary>
/// Menus et panneaux du dock : un clic ailleurs ou Échap doit les fermer, et l'application active doit le redevenir
/// aussitôt.
/// </summary>
internal sealed class DockTrials
{
    private const int StaysOpenMs = 800;
    private const string HiddenIconsGlyph = "\uE70E";
    private const string TrayIconName = "Icône d'essai";

    private readonly HaayaaApp _app;
    private readonly OtherApp _other;
    private readonly Timeline _timeline;

    private DockTrials(HaayaaApp app, OtherApp other, Timeline timeline)
    {
        _app = app;
        _other = other;
        _timeline = timeline;

        // Attente large : la toute première lecture par UI Automation prend plusieurs secondes sur une machine neuve.
        if (!Program.WaitUntil(() => Clock.Name is not null, 30000))
        {
            throw new InvalidOperationException($"heure du dock illisible, dock {(app.Dock == IntPtr.Zero ? "absent" : "affiché")}, " +
                                                $"au premier plan : {Native.Describe(Native.GetForegroundWindow())}");
        }
    }

    /// <summary>Indicateurs du dock, de gauche à droite : icônes cachées (s'il y en a), réseau, son…, bureau.</summary>
    private List<(string Name, int X, int Y)> Indicators => DockItems(ControlType.Text).Where(t => t.Name is [>= '\uE000']).ToList();

    private (string Name, int X, int Y) Clock => DockItems(ControlType.Text).FirstOrDefault(t => t.Name.Contains(':'));

    /// <summary>Tout ce qui doit fermer un menu ou un panneau.</summary>
    public static void RunDismissTrials(string exe, OtherApp other) => Run(exe, other, replaceTaskbar: false, trials => trials.DismissTrials());

    /// <summary>Le reste : entrées choisies, clics sur les icônes, dock qui remplace la barre des tâches.</summary>
    public static void RunUsageTrials(string exe, OtherApp other)
    {
        Run(exe, other, replaceTaskbar: false, trials =>
        {
            trials.ChoiceTrials();
            trials.ActiveAppTrials();
        });
        Run(exe, other, replaceTaskbar: true, trials =>
        {
            trials.HiddenIconTrials();
            trials.HidingTrials();
        });
    }

    private static void Run(string exe, OtherApp other, bool replaceTaskbar, Action<DockTrials> run)
    {
        // Seules icônes du dock : l'autre application, puis un programme fermé.
        var pins = new[] { new { path = Environment.ProcessPath! }, new { path = Path.Combine(Environment.SystemDirectory, "winver.exe") } };
        using var app = new HaayaaApp(exe, new { replaceTaskbar, showRunningApps = false, pins });
        using var timeline = new Timeline(app.Id);
        run(new DockTrials(app, other, timeline));
    }

    private void DismissTrials()
    {
        (string Name, Action Open)[] targets =
        [
            ("Menu du dock", RightClickClock),
            ("Menu d'une application", () => ClickIcon(0, right: true)),
            ("Panneau Réseau", ClickNetwork),
        ];
        foreach (var (name, open) in targets)
        {
            Trial($"{name}, clic dans l'application active", open, _other.Click, OtherAppInFront);
            Trial($"{name}, clic sur un widget", open, () => ClickDesktop(onWidget: true), OtherAppInFront);
            Trial($"{name}, clic sur le bureau", open, () => ClickDesktop(), () =>
                Program.WaitUntil(() => Native.GetForegroundWindow() != _app.Dock, 1000) ? null : "le dock garde le premier plan");
            Trial($"{name}, Échap", open, PressEscape, OtherAppInFront);
            Trial($"{name}, Alt+F4", open, Native.PressAltF4, () => _app.Dock == IntPtr.Zero ? "le dock s'est fermé" : OtherAppInFront());
            Trial($"{name}, touche Windows", open, PressWindows, LauncherThenOtherApp);
        }

        Trial("Menu du dock fermé, puis lanceur", RightClickClock, PressEscape, () =>
        {
            Thread.Sleep(500);
            PressWindows();
            return LauncherThenOtherApp();
        });

        Trial("Bureau au premier plan, menu du dock, Échap", () =>
        {
            ClickDesktop();
            RightClickClock();
        }, PressEscape, DesktopInFront);
        Trial("Bureau au premier plan, panneau Réseau, clic dans une application", () =>
        {
            ClickDesktop();
            ClickNetwork();
        }, _other.Click, OtherAppInFront);

        Trial("Panneau Réseau, second clic sur l'indicateur", ClickNetwork, ClickNetwork, () =>
            Program.WaitUntil(() => _app.Menu != IntPtr.Zero, 800) ? "le panneau s'est rouvert" : OtherAppInFront());
        Trial("Panneau Réseau puis panneau Son, clic dans l'application active", () =>
        {
            ClickNetwork();
            Program.WaitUntil(() => _app.Menu != IntPtr.Zero, 5000);
            ClickSound();
            Thread.Sleep(600);
        }, _other.Click, OtherAppInFront);
    }

    /// <summary>Entrées choisies dans un menu : ce qu'elles ouvrent passe devant, sinon l'application active le redevient.</summary>
    private void ChoiceTrials()
    {
        Trial("Menu du dock, « Effet de loupe »", RightClickClock, () => Program.Choose(_app, "Effet de loupe"), OtherAppInFront);

        Trial("Menu du dock, « Réglages du dock… » au clavier", RightClickClock,
            () => Program.ChooseByKeyboard(_app, _timeline, "Réglages du dock…"), () => Program.SettingsInFront(_app, _timeline));
        Program.CloseSettings(_app);
        Trial("Menu du dock, « Réglages du dock… » à la souris", RightClickClock,
            () => Program.Choose(_app, "Réglages du dock…"), () => Program.SettingsInFront(_app, _timeline));

        // Réglages restés ouverts : Haayaa a déjà le premier plan quand le menu ou le panneau s'ouvre.
        Trial("Réglages au premier plan, menu du dock, clic dans les réglages", () =>
        {
            Program.ClickTitleBar(_app.SettingsWindow);
            RightClickClock();
        }, () => Program.ClickTitleBar(_app.SettingsWindow), () => Program.SettingsInFront(_app, _timeline));
        Trial("Réglages au premier plan, panneau Réseau, Échap", () =>
        {
            Program.ClickTitleBar(_app.SettingsWindow);
            ClickNetwork();
        }, PressEscape, () => Program.SettingsInFront(_app, _timeline));
        Program.CloseSettings(_app);

        Trial("Menu d'une application fermée, « Ouvrir »", () => ClickIcon(1, right: true), () => Program.Choose(_app, "Ouvrir"), () =>
        {
            var error = InFront("winver", h => Native.ProgramOf(h) == "winver", 10000);
            PressEscape();
            return error ?? OtherAppInFront();
        });

        _other.AsksBeforeClosing = true;
        Trial("Menu d'une application, « Fermer la fenêtre »", () => ClickIcon(0, right: true), () => Program.Choose(_app, "Fermer la fenêtre"), () =>
        {
            var error = InFront("la question de l'application", h => Native.ClassOf(h) == Native.DialogClass && Native.PidOf(h) == Environment.ProcessId, 3000);
            PressEscape();
            return error ?? OtherAppInFront();
        });
        _other.AsksBeforeClosing = false;

        Trial("Panneau Réseau, « Paramètres réseau »", ClickNetwork, ClickLastButton, () =>
        {
            var error = InFront("les Paramètres de Windows", h => Native.ProgramOf(h) is "ApplicationFrameHost" or "SystemSettings", 20000);
            if (error is null)
            {
                Native.PostMessage(Native.GetForegroundWindow(), Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }

            return error ?? OtherAppInFront();
        });
    }

    /// <summary>Un clic sur l'icône de l'application active la réduit, même s'il vient de fermer un menu.</summary>
    private void ActiveAppTrials()
    {
        Program.Trial("Clic sur l'icône de l'application active", _timeline, () =>
        {
            Reset();
            ClickIcon(0);
            return MinimizedThenRestored();
        });
        Trial("Menu du dock, clic sur l'icône de l'application active", RightClickClock, () => ClickIcon(0), MinimizedThenRestored);
        Trial("Panneau Réseau, clic sur l'icône de l'application active", ClickNetwork, () => ClickIcon(0), MinimizedThenRestored);
    }

    /// <summary>Icônes cachées, affichées par le dock quand il remplace la barre des tâches.</summary>
    private void HiddenIconTrials()
    {
        _other.ShowTrayIcon(TrayIconName);
        if (!Program.WaitUntil(() => Indicators.FirstOrDefault().Name == HiddenIconsGlyph, 10000))
        {
            throw new InvalidOperationException("pas d'icônes cachées dans le dock");
        }

        Trial("Icônes cachées, clic dans l'application active", OpenHiddenIcons, _other.Click, OtherAppInFront);
        Trial("Icônes cachées, Échap", OpenHiddenIcons, PressEscape, OtherAppInFront);
        Trial("Menu de Haayaa dans les icônes cachées, clic dans l'application active", () => RightClickHiddenIcon("Haayaa"), _other.Click, OtherAppInFront);
        Trial("Menu de Haayaa dans les icônes cachées, Échap", () => RightClickHiddenIcon("Haayaa"), PressEscape, OtherAppInFront);

        // Le menu d'une autre application s'ouvre après la fermeture du panneau : il doit prendre le premier plan et le garder.
        Program.Trial("Menu d'une autre application dans les icônes cachées", _timeline, () =>
        {
            Reset();
            RightClickHiddenIcon(TrayIconName);
            if (!Program.WaitUntil(() => _other.TrayMenuOpen, 3000))
            {
                return "le menu ne s'est pas ouvert";
            }

            if (Program.WaitUntil(() => !_other.TrayMenuOpen, 1500))
            {
                return "le menu s'est refermé tout seul";
            }

            _other.Click();
            return Program.WaitUntil(() => !_other.TrayMenuOpen, 1500) ? null : "le menu ne s'est pas fermé";
        });

        Program.Trial("Barre des tâches de Windows toujours masquée", _timeline, () =>
            Native.IsWindowVisible(Taskbar.Main) ? "la barre des tâches de Windows est visible" : null);
    }

    /// <summary>Dock effacé devant une application agrandie ou en plein écran, et masquage automatique.</summary>
    private void HidingTrials()
    {
        var clock = Find("horloge", () => Clock);
        bool Shown() => Native.WindowAt(clock.X, clock.Y) == _app.Dock;

        // Fait revenir le dock au bord de l'écran, ouvre son menu, s'en éloigne : il reste, et l'application ne bouge pas.
        string? OpenFromEdge(Action dismiss)
        {
            if (!Program.WaitUntil(() => !Shown(), 8000))
            {
                return "le dock ne s'efface pas";
            }

            Native.GetWindowRect(_other.Handle, out var before);
            Native.MoveMouse(clock.X, Native.GetSystemMetrics(1) - 1);
            if (!Program.WaitUntil(Shown, 3000))
            {
                return "le dock ne revient pas au bord de l'écran";
            }

            Thread.Sleep(400); // fin de son arrivée
            var stayed = false;
            var error = Program.OpenThenDismiss(_app, _timeline, () =>
            {
                RightClickClock();
                Program.WaitUntil(() => _app.Menu != IntPtr.Zero, 5000);
                Native.MoveMouse(100, 300);
            }, () =>
            {
                stayed = Shown();
                dismiss();
            }, 2500) ?? (stayed ? OtherAppInFront() : "le dock s'est effacé alors que son menu était ouvert");
            if (error is not null)
            {
                return error;
            }

            Native.MoveMouse(100, 300);
            Native.GetWindowRect(_other.Handle, out var after);
            return after.ToString() != before.ToString() ? $"l'application est passée de {before} à {after}"
                : Program.WaitUntil(() => !Shown(), 5000) ? null : "le dock ne s'efface plus";
        }

        Program.Trial("Application agrandie, menu du dock, Échap", _timeline, () =>
        {
            Reset();
            _other.Maximize();
            var error = OpenFromEdge(PressEscape);
            _other.Restore();
            return error ?? (Program.WaitUntil(Shown, 5000) ? null : "le dock ne revient pas");
        });

        Program.Trial("Application en plein écran", _timeline, () =>
        {
            Reset();
            _other.FillScreen();
            var hidden = Program.WaitUntil(() => _app.Dock == IntPtr.Zero, 5000);
            _other.Restore();
            return !hidden ? "le dock ne s'efface pas" : Program.WaitUntil(() => _app.Dock != IntPtr.Zero, 5000) ? null : "le dock ne revient pas";
        });

        // Réglage pris une seule fois, même si l'essai est refait : l'entrée du menu le retire quand il est déjà pris.
        var autoHides = false;
        Program.Trial("« Masquer automatiquement », puis menu du dock, clic dans l'application active", _timeline, () =>
        {
            Reset();
            if (!autoHides)
            {
                RightClickClock();
                Program.WaitUntil(() => _app.Menu != IntPtr.Zero, 5000);
                Program.Choose(_app, "Masquer automatiquement");
                _other.Click();
                autoHides = Program.WaitUntil(() => !Shown(), 8000);
            }

            return autoHides ? OpenFromEdge(_other.Click) : "le dock ne s'efface pas";
        });
    }

    /// <summary>Un essai : l'autre application est active, le menu s'ouvre puis se ferme ; <paramref name="after"/> vérifie la suite.</summary>
    private void Trial(string name, Action open, Action dismiss, Func<string?> after) =>
        Program.Trial(name, _timeline, () =>
        {
            Reset();
            return Program.OpenThenDismiss(_app, _timeline, open, dismiss, StaysOpenMs) ?? after();
        });

    /// <summary>Plus rien d'ouvert, et l'autre application active.</summary>
    private void Reset()
    {
        // Menu laissé par un essai raté : un clic sur le dock lui-même, entre les applications et les indicateurs, le ferme.
        for (var i = 0; i < 3 && _app.Menu != IntPtr.Zero; i++)
        {
            var first = Find("indicateurs", () => Indicators.FirstOrDefault());
            Native.Click(first.X - 24, first.Y);
            Thread.Sleep(500);
        }

        Native.UncoverDesktop(_app.Id);
        _other.Uncover();
        _other.Click();
    }

    /// <summary>Éléments du dock lui-même, de gauche à droite (UI Automation y range aussi ceux du menu ouvert).</summary>
    private IEnumerable<(string Name, int X, int Y)> DockItems(ControlType type)
    {
        var dock = _app.Dock;
        return Taskbar.Items(dock, type).Where(i => Native.WindowAt(i.X, i.Y) == dock).OrderBy(i => i.X);
    }

    /// <summary>Élément relu tant qu'il manque : Haayaa refait parfois une liste, qui paraît vide pendant ce temps.</summary>
    private static (string Name, int X, int Y) Find(string what, Func<(string Name, int X, int Y)> read)
    {
        (string Name, int X, int Y) item = default;
        return Program.WaitUntil(() => (item = read()).Name is not null, 3000) ? item
            : throw new InvalidOperationException($"introuvable à l'écran : {what}");
    }

    private void RightClickClock() => Click(Find("horloge", () => Clock), right: true);

    private void ClickIcon(int index, bool right = false) =>
        Click(Find($"icône {index + 1} du dock", () => DockItems(ControlType.Image).ElementAtOrDefault(index)), right);

    private void ClickNetwork() => Click(Find("indicateur Réseau", () => Indicators.FirstOrDefault(i => i.Name != HiddenIconsGlyph)));

    private void ClickSound() => Click(Find("indicateur Son", () => Indicators.Where(i => i.Name != HiddenIconsGlyph).ElementAtOrDefault(1)));

    private void ClickLastButton() => Click(Find("bouton du panneau", () => Taskbar.Items(_app.Menu, ControlType.Button).LastOrDefault()));

    private void OpenHiddenIcons() => Click(Find("flèche des icônes cachées", () => Indicators.FirstOrDefault(i => i.Name == HiddenIconsGlyph)));

    private void RightClickHiddenIcon(string name)
    {
        OpenHiddenIcons();
        Program.WaitUntil(() => _app.Menu != IntPtr.Zero, 5000);
        Thread.Sleep(400); // fin de l'ouverture
        var panel = _app.Menu;
        Click(Find($"{name} dans les icônes cachées", () =>
            Taskbar.Items(panel, ControlType.Text).FirstOrDefault(t => t.Name.StartsWith(name, StringComparison.Ordinal))), right: true);
        Program.WaitUntil(() => _app.Menu != panel, 3000);
    }

    private static void Click((string Name, int X, int Y) item, bool right = false) => Native.Click(item.X, item.Y, right);

    private void ClickDesktop(bool onWidget = false)
    {
        var (x, y) = Native.DesktopPoint(onWidget, _app.Id);
        Native.Click(x, y);
    }

    private static void PressEscape() => Native.Press(Native.VK_ESCAPE);

    private static void PressWindows() => Native.Press(Native.VK_WINDOWS);

    /// <summary>Le lanceur, ouvert par la touche Windows, rend le premier plan à l'application active en se fermant.</summary>
    private string? LauncherThenOtherApp()
    {
        var error = InFront("le lanceur", h => Native.TitleOf(h) == "Haayaa — Applications", 5000);
        PressEscape();
        return error ?? OtherAppInFront();
    }

    private string? OtherAppInFront() => InFront("l'application active", h => h == _other.Handle);

    private static string? DesktopInFront() => InFront("le bureau", h => Native.ClassOf(h) is "Progman" or "WorkerW");

    /// <summary>La fenêtre attendue passe au premier plan, et y reste.</summary>
    private static string? InFront(string expected, Func<IntPtr, bool> match, int timeoutMs = 1000)
    {
        if (Program.WaitUntil(() => match(Native.GetForegroundWindow()), timeoutMs))
        {
            Thread.Sleep(300);
        }

        var front = Native.GetForegroundWindow();
        return match(front) ? null : $"au premier plan : {Native.Describe(front)}, au lieu de {expected}";
    }

    private string? MinimizedThenRestored()
    {
        if (!Program.WaitUntil(() => Native.IsIconic(_other.Handle), 2000))
        {
            return "l'application n'est pas réduite";
        }

        Thread.Sleep(600); // pas de double clic
        ClickIcon(0);
        return OtherAppInFront();
    }
}
