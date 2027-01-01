using System.Windows.Automation;

namespace Haayaa.TrayMenuCheck;

/// <summary>
/// Galerie de widgets, avec les gestes d'un utilisateur : onglet « Disponibles », « Installer », autorisations refusées
/// depuis les réglages puis accordées depuis « Ajouter un widget ». Le widget doit alors s'afficher sur le bureau.
/// </summary>
internal sealed class GalleryTrials
{
    private const string WidgetId = "haayaa.hue";

    private readonly HaayaaApp _app;
    private readonly Timeline _timeline;

    private GalleryTrials(HaayaaApp app, Timeline timeline)
    {
        _app = app;
        _timeline = timeline;
    }

    /// <summary>Demande d'autorisations ouverte (zéro sinon).</summary>
    private IntPtr Permissions => _app.Window("Installer « Philips Hue »");

    private bool Installed => File.Exists(Path.Combine(_app.Data, "roaming", "widgets", WidgetId, "manifest.json"));

    /// <param name="gallery">Dossier préparé par build/gallery.ps1.</param>
    public static void Run(string exe, string gallery)
    {
        using var app = new HaayaaApp(exe, arguments: ["--gallery", Path.GetFullPath(gallery)]);
        using var timeline = new Timeline(app.Id);
        var trials = new GalleryTrials(app, timeline);
        Program.Trial("Réglages › Widgets › Disponibles, « Installer » puis « Annuler »", timeline, trials.CancelFromSettings);
        Program.CloseSettings(app);
        Program.Trial("Ajouter un widget › Disponibles, « Installer » puis autorisations accordées", timeline, trials.InstallFromPanel);
    }

    private string? CancelFromSettings()
    {
        if (ChooseInMenu("Réglages…") is { } error)
        {
            return error;
        }

        var settings = WaitForWindow("les réglages", () => _app.SettingsWindow);
        Click("page Widgets", settings, ControlType.Text, "Widgets");
        OpenPermissions(settings);
        Click("bouton Annuler", Permissions, ControlType.Button, "Annuler");
        if (!Program.WaitUntil(() => Permissions == IntPtr.Zero, 3000))
        {
            return "la demande d'autorisations ne se ferme pas";
        }

        Find("bouton Installer, de nouveau proposé", settings, ControlType.Button, "Installer");
        return Installed ? "le widget est installé malgré « Annuler »" : null;
    }

    private string? InstallFromPanel()
    {
        if (ChooseInMenu("Ajouter un widget…") is { } error)
        {
            return error;
        }

        var panel = WaitForWindow("le panneau « Ajouter un widget »", () => _app.Window("Ajouter un widget"));
        OpenPermissions(panel);
        Click("bouton Installer de la demande d'autorisations", Permissions, ControlType.Button, "Installer");
        if (!Program.WaitUntil(() => Installed, 10000))
        {
            return "le widget n'est pas installé";
        }

        _timeline.Note("widget installé");
        Find("message « tous les widgets »", panel, ControlType.Text, "Vous avez déjà tous les widgets de la galerie.");

        // Écrit quand le widget, une fois sur le bureau, demande l'état des lumières : sa page fonctionne, avec son autorisation.
        return Program.WaitUntil(() => _app.Log.Any(l => l.Contains("[hue] Hue Sync : ", StringComparison.Ordinal)), 20000)
            ? null
            : "le widget ne fonctionne pas sur le bureau";
    }

    private string? ChooseInMenu(string entry)
    {
        // Demande laissée par un essai raté : elle bloquerait les autres fenêtres de Haayaa.
        Native.PostMessage(Permissions, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        Program.WaitUntil(() => Permissions == IntPtr.Zero, 3000);
        return Program.OpenThenDismiss(_app, _timeline, _app.RequestMenu, () => Program.Choose(_app, entry), 500);
    }

    /// <summary>Onglet « Disponibles », puis « Installer » : la demande d'autorisations doit s'afficher, et passer devant.</summary>
    private void OpenPermissions(IntPtr window)
    {
        Click("onglet Disponibles", window, ControlType.RadioButton, "Disponibles");
        Click("bouton Installer", window, ControlType.Button, "Installer");
        var dialog = WaitForWindow("la demande d'autorisations", () => Permissions);
        if (!Program.WaitUntil(() => Native.GetForegroundWindow() == dialog, 3000))
        {
            throw new InvalidOperationException($"au premier plan : {Native.Describe(Native.GetForegroundWindow())}, au lieu de la demande d'autorisations");
        }
    }

    private IntPtr WaitForWindow(string what, Func<IntPtr> find)
    {
        var window = IntPtr.Zero;
        if (!Program.WaitUntil(() => (window = find()) != IntPtr.Zero, 15000))
        {
            throw new InvalidOperationException($"{what} : rien ne s'ouvre");
        }

        _timeline.Note($"ouvert : {what}");
        Thread.Sleep(500); // fin de la mise en place
        return window;
    }

    private void Click(string what, IntPtr window, ControlType type, string name)
    {
        var (x, y) = Find(what, window, type, name);
        if (Native.WindowAt(x, y) != window)
        {
            throw new InvalidOperationException($"{what} couvert par {Native.Describe(Native.WindowAt(x, y))}");
        }

        Native.Click(x, y);
        _timeline.Note($"clic : {what}");
        Thread.Sleep(300);
    }

    /// <summary>Élément de la fenêtre qui porte ce nom, le plus à gauche s'il y en a plusieurs.</summary>
    private static (int X, int Y) Find(string what, IntPtr window, ControlType type, string name)
    {
        (string Name, int X, int Y) item = default;
        return Program.WaitUntil(() => (item = Taskbar.Items(window, type).Where(i => i.Name == name).OrderBy(i => i.X).FirstOrDefault()).Name is not null, 15000)
            ? (item.X, item.Y)
            : throw new InvalidOperationException($"introuvable à l'écran : {what}");
    }
}
