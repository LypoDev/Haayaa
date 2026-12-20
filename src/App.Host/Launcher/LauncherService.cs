using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Launcher;
using Haayaa.Host.Dock;
using Haayaa.Native.Shell;

namespace Haayaa.Host.Launcher;

/// <summary>Action du menu d'alimentation du lanceur.</summary>
public enum PowerAction
{
    Lock,
    Sleep,
    SignOut,
    Restart,
    Shutdown,
}

/// <summary>
/// Lanceur d'applications (bouton Démarrer du dock) : liste des applications installées, accueil modifiable
/// (épingles et groupes, enregistrés dans launcher.json) et fenêtre centrée sur l'écran.
/// </summary>
public sealed class LauncherService : IDisposable
{
    /// <summary>Applications proposées dans l'accueil par défaut (identifiants du dossier « Applications »).</summary>
    private static readonly string[] s_defaultPinned =
    {
        "Microsoft.Windows.Explorer",
        "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
        "MSEdge",
        "Microsoft.WindowsStore_8wekyb3d8bbwe!App",
        "Microsoft.Windows.Photos_8wekyb3d8bbwe!App",
    };

    private static readonly (string Id, string Name)[] s_defaultUtilities =
    {
        ("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "Calculatrice"),
        ("Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", "Bloc-notes"),
        ("Microsoft.ScreenSketch_8wekyb3d8bbwe!App", "Outil Capture d'écran"),
        ("Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", "Terminal"),
        ("Microsoft.Paint_8wekyb3d8bbwe!App", "Paint"),
        (@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\Taskmgr.exe", "Gestionnaire des tâches"),
    };

    private readonly AppHost? _app;
    private readonly LauncherStore _store;
    private readonly IconLoader _icons = new();
    private readonly Dictionary<string, ImageSource?> _syncIcons = new(StringComparer.OrdinalIgnoreCase);
    private List<InstalledApp> _apps = new();
    private DateTime _loadedAt = DateTime.MinValue;
    private Task? _loading;
    private LauncherWindow? _window;
    private DateTime _hiddenAt = DateTime.MinValue;
    private bool _disposed;

    public LauncherService(AppHost? app, string layoutPath)
    {
        _app = app;
        _store = LauncherStore.Load(layoutPath);
        _store.Changed += _ => LayoutChanged?.Invoke();
    }

    /// <summary>Applications installées (triées par nom ; vide tant que la liste n'a pas été lue).</summary>
    public IReadOnlyList<InstalledApp> Apps => _apps;

    /// <summary>Vrai une fois la liste des applications lue au moins une fois.</summary>
    public bool AppsLoaded => _loadedAt != DateTime.MinValue;

    public LauncherLayout Layout => _store.Current;

    /// <summary>Icônes lues sur le thread appelant (rendu hors écran pour les diagnostics).</summary>
    public bool SynchronousIcons { get; init; }

    /// <summary>La liste des applications a été relue (thread UI).</summary>
    public event Action? AppsChanged;

    /// <summary>L'accueil a changé (thread UI).</summary>
    public event Action? LayoutChanged;

    public bool IsOpen => _window is { IsVisible: true };

    // ------------------------------------------------------------------ Fenêtre

    /// <summary>Ouvre le lanceur, ou le ferme s'il est déjà ouvert (bouton Démarrer du dock).</summary>
    public void Toggle()
    {
        if (IsOpen)
        {
            Hide();
            return;
        }

        // Le clic qui vient de fermer le lanceur (perte du focus) ne doit pas le rouvrir.
        if (DateTime.UtcNow - _hiddenAt < TimeSpan.FromMilliseconds(300))
        {
            return;
        }

        Show();
    }

    public void Show()
    {
        if (_disposed)
        {
            return;
        }

        EnsureWindow().ShowLauncher();
        RefreshApps(maxAge: TimeSpan.FromMinutes(1));
    }

    /// <summary>Crée la fenêtre à l'avance, masquée (touche Windows : ouverture immédiate dès le premier appui).</summary>
    public void Prepare()
    {
        if (!_disposed)
        {
            EnsureWindow().Prepare();
        }
    }

    private LauncherWindow EnsureWindow()
    {
        if (_window is null)
        {
            _window = new LauncherWindow(this);
            _window.Hidden += () => _hiddenAt = DateTime.UtcNow;
        }

        return _window;
    }

    public void Hide() => _window?.HideLauncher();

    /// <summary>État de la fenêtre (diagnostic).</summary>
    public string Describe() => _window?.Describe() ?? "fenêtre non créée";

    /// <summary>Lit (ou relit) la liste des applications en arrière-plan si elle date de plus de <paramref name="maxAge"/>.</summary>
    public Task RefreshApps(TimeSpan maxAge)
    {
        if (_loading is { IsCompleted: false })
        {
            return _loading;
        }

        if (DateTime.UtcNow - _loadedAt < maxAge)
        {
            return Task.CompletedTask;
        }

        _loading = LoadAppsAsync();
        return _loading;
    }

    /// <summary>Lit la liste des applications sur le thread appelant (STA ; rendu hors écran).</summary>
    public void LoadAppsNow() => SetApps(AppCatalog.Enumerate());

    private async Task LoadAppsAsync()
    {
        try
        {
            var apps = await AppCatalog.EnumerateAsync();
            if (!_disposed)
            {
                SetApps(apps);
            }
        }
        catch (Exception ex)
        {
            Log.Error("[lanceur] lecture des applications installées impossible", ex);
        }
    }

    private void SetApps(List<InstalledApp> apps)
    {
        var changed = apps.Count != _apps.Count || !apps.Zip(_apps).All(p => p.First == p.Second);
        _apps = apps;
        _loadedAt = DateTime.UtcNow;
        if (_store.IsNew && apps.Count > 0)
        {
            ComposeDefaultLayout();
        }

        if (changed)
        {
            AppsChanged?.Invoke();
        }
    }

    public InstalledApp? Find(string id) => _apps.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

    public Task<ImageSource?> GetIconAsync(InstalledApp app, int pixels)
    {
        if (!SynchronousIcons)
        {
            return _icons.GetAsync(app.ParsingName, pixels);
        }

        var key = $"{app.ParsingName}|{pixels}";
        if (!_syncIcons.TryGetValue(key, out var image))
        {
            image = IconLoader.ToImageSource(ShellIcons.GetIcon(app.ParsingName, pixels));
            _syncIcons[key] = image;
        }

        return Task.FromResult(image);
    }

    // ------------------------------------------------------------------ Accueil

    public void Update(Action<LauncherLayout> mutate) => _store.Update(mutate);

    /// <summary>
    /// Premier lancement : épingles du dock et quelques applications de Windows, plus un groupe d'exemple
    /// « Utilitaires Windows » (applications présentes uniquement).
    /// </summary>
    private void ComposeDefaultLayout()
    {
        var pinned = new List<string>();
        foreach (var pin in _app?.Settings.Current.Dock.Pins ?? new List<Core.Settings.DockPin>())
        {
            if (MatchDockPin(pin) is { } app)
            {
                pinned.Add(app.Id);
            }
        }

        pinned.AddRange(s_defaultPinned.Select(Find).OfType<InstalledApp>().Select(a => a.Id));
        var utilities = s_defaultUtilities
            .Select(u => Find(u.Id) ?? _apps.FirstOrDefault(a => string.Equals(a.Name, u.Name, StringComparison.CurrentCultureIgnoreCase)))
            .OfType<InstalledApp>()
            .Select(a => a.Id)
            .ToList();

        _store.Update(l =>
        {
            foreach (var id in pinned)
            {
                l.Pin(id);
            }

            if (utilities.Count > 0)
            {
                l.AddGroup("Utilitaires Windows", utilities);
            }
        });
        Log.Info($"[lanceur] accueil par défaut : {Layout.Pinned.Count} épingle(s), {utilities.Count} application(s) dans « Utilitaires Windows »");
    }

    private InstalledApp? MatchDockPin(Core.Settings.DockPin pin)
    {
        var resolved = ResolvedPin.Resolve(pin);
        if (pin.Path is { } path && path.StartsWith(DockApps.AppsFolderPrefix, StringComparison.OrdinalIgnoreCase) &&
            Find(path[DockApps.AppsFolderPrefix.Length..]) is { } byId)
        {
            return byId;
        }

        if (resolved.AppId is { } aumid && Find(aumid) is { } byAumid)
        {
            return byAumid;
        }

        return resolved.TargetPath is { } target
            ? _apps.FirstOrDefault(a => string.Equals(a.TargetPath, target, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    // ------------------------------------------------------------------ Actions

    /// <summary>Ouvre une application (le lanceur se ferme).</summary>
    public void Launch(InstalledApp app, bool asAdmin = false)
    {
        Hide();
        Log.Info($"[lanceur] ouverture : {app.Name}{(asAdmin ? " (administrateur)" : string.Empty)}");
        var error = DockApps.Launch(app.ParsingName, asAdmin: asAdmin);
        if (error is not null && asAdmin && app.TargetPath is { } exe && File.Exists(exe))
        {
            // Élévation refusée par l'élément du dossier « Applications » : programme lancé directement.
            error = DockApps.Launch(exe, asAdmin: true);
        }

        if (error is not null)
        {
            _app?.Tray.ShowNotification($"Impossible d'ouvrir {app.Name}", error);
        }
    }

    /// <summary>Ouvre une page des Paramètres, un dossier… (le lanceur se ferme).</summary>
    public void Open(string target)
    {
        Hide();
        DockApps.Launch(target);
    }

    /// <summary>Ouvre l'Explorateur sur le programme d'une application de bureau, sélectionné.</summary>
    public void OpenLocation(InstalledApp app)
    {
        if (app.TargetPath is not { } target || !File.Exists(target))
        {
            return;
        }

        Hide();
        var pidl = IntPtr.Zero;
        try
        {
            if (SHParseDisplayName(target, IntPtr.Zero, out pidl, 0, out _) == 0 && pidl != IntPtr.Zero)
            {
                SHOpenFolderAndSelectItems(pidl, 0, null, 0);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("[lanceur] emplacement du fichier : " + ex.Message);
        }
        finally
        {
            if (pidl != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(pidl);
            }
        }
    }

    public void OpenWindowsStart()
    {
        Hide();
        WindowsTaskbar.OpenStartMenu();
    }

    public bool IsPinnedToDock(InstalledApp app) => _app?.Dock?.IsAppPinned(app) == true;

    public bool DockAvailable => _app?.Dock?.IsActive == true;

    public void TogglePinToDock(InstalledApp app)
    {
        if (_app?.Dock is not { } dock)
        {
            return;
        }

        if (dock.IsAppPinned(app))
        {
            dock.UnpinApp(app);
        }
        else
        {
            dock.PinApp(app);
        }
    }

    public void Power(PowerAction action)
    {
        Hide();
        Log.Info($"[lanceur] alimentation : {action}");
        try
        {
            switch (action)
            {
                case PowerAction.Lock:
                    LockWorkStation();
                    break;
                case PowerAction.Sleep:
                    SetSuspendState(false, false, false);
                    break;
                case PowerAction.SignOut:
                    ExitWindowsEx(0 /* EWX_LOGOFF */, 0);
                    break;
                case PowerAction.Restart:
                    RunShutdown("/r /t 0");
                    break;
                case PowerAction.Shutdown:
                    RunShutdown("/s /t 0");
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[lanceur] action d'alimentation {action}", ex);
        }
    }

    private static void RunShutdown(string arguments)
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");
        using var _ = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false, CreateNoWindow = true });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _window?.Close();
        _window = null;
        _icons.Dispose();
        _store.Dispose();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ExitWindowsEx(uint uFlags, uint dwReason);

    [DllImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool forceCritical, [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindingContext, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr pidlFolder, uint cidl, IntPtr[]? apidl, uint dwFlags);
}
