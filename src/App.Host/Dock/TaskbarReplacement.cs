using System.Text.Json;
using System.Windows.Threading;
using Haayaa.Core;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.IO;
using Haayaa.Native.Interop;
using Haayaa.Native.Shell;
using Haayaa.Native.Windows;

namespace Haayaa.Host.Dock;

/// <summary>
/// Option « remplacer la barre des tâches » : masque la barre des tâches de Windows tant que le dock est actif.
/// <para>
/// Sûreté : l'état d'origine (masquage automatique activé ou non) est écrit sur disque AVANT toute modification.
/// Il est restauré à la désactivation, à la fermeture de l'application, en cas d'exception fatale, par le gardien dès
/// qu'elle est interrompue brutalement (voir <see cref="TaskbarGuard"/>), et à défaut au démarrage suivant (voir
/// <see cref="RecoverIfNeeded"/>).
/// </para>
/// </summary>
public sealed class TaskbarReplacement : IDisposable
{
    /// <summary>
    /// Fichier d'état, à un emplacement fixe (indépendant de --data-dir) : la barre des tâches est une ressource
    /// unique du système, toute instance doit pouvoir la restaurer.
    /// </summary>
    public static readonly string StateFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name, "taskbar-state.json");

    /// <summary>Message demandant à l'instance en cours de rétablir la barre des tâches (« --restore-taskbar »).</summary>
    public static readonly uint RestoreMessage = User32.RegisterWindowMessage(AppInfo.Name + ".RestoreTaskbar");

    /// <summary>Signal nommé ouvert tant qu'une instance masque la barre des tâches (une autre instance ne doit pas la « récupérer »).</summary>
    private static readonly string s_activeSignalName = "Local\\" + AppInfo.Name + ".TaskbarReplacement";

    private readonly string _stateFile;
    private readonly MessageWindow _messages;
    private readonly DispatcherTimer _watchdog;
    private SavedState? _state;
    private EventWaitHandle? _activeSignal;

    public TaskbarReplacement(string stateFile, MessageWindow messages)
    {
        _stateFile = stateFile;
        _messages = messages;
        _messages.TaskbarCreated += OnTaskbarCreated;

        // L'Explorateur réaffiche parfois sa barre (passage en masquage automatique, changement d'écran, notification) :
        // on la masque de nouveau. Contrôle fréquent (vérifié en conditions réelles : juste après l'activation du
        // masquage automatique, l'Explorateur réaffiche sa barre ; avec 2 s, elle restait visible jusqu'au contrôle suivant).
        // Le coût est négligeable (une énumération des fenêtres de premier niveau).
        _watchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _watchdog.Tick += (_, _) =>
        {
            if (_state is not null && WindowsTaskbar.IsAnyVisible())
            {
                WindowsTaskbar.SetVisible(false);
            }
        };
    }

    /// <summary>Vrai si la barre des tâches de Windows est actuellement masquée par l'application.</summary>
    public bool IsActive => _state is not null;

    /// <summary>Masque la barre des tâches de Windows (sans effet si c'est déjà fait).</summary>
    public void Enable()
    {
        if (_state is not null)
        {
            return;
        }

        if (WindowsTaskbar.Primary == IntPtr.Zero)
        {
            Log.Warn("[dock] barre des tâches introuvable (Explorateur arrêté ?) : remplacement différé");
            return;
        }

        var state = new SavedState { PreviousAutoHide = WindowsTaskbar.IsAutoHide(), Since = DateTimeOffset.Now };

        // Le signal avant l'état : un gardien qui verrait l'état sans le signal le croirait abandonné.
        _activeSignal = new EventWaitHandle(false, EventResetMode.ManualReset, s_activeSignalName);
        try
        {
            AtomicFile.WriteAllText(_stateFile, JsonSerializer.Serialize(state, JsonDefaults.Files));
        }
        catch
        {
            _activeSignal.Dispose();
            _activeSignal = null;
            throw;
        }

        _state = state;

        // Le masquage automatique libère l'espace réservé par la barre ; la fenêtre est ensuite cachée.
        WindowsTaskbar.SetAutoHide(true);
        WindowsTaskbar.SetVisible(false);
        _watchdog.Start();
        Log.Info($"[dock] barre des tâches de Windows masquée (masquage automatique d'origine : {(state.PreviousAutoHide ? "oui" : "non")})");
        TaskbarGuard.EnsureStarted();
    }

    /// <summary>Réaffiche la barre des tâches de Windows dans son état d'origine.</summary>
    public void Disable()
    {
        if (_state is null)
        {
            return;
        }

        _watchdog.Stop();
        Restore(_state.PreviousAutoHide);
        _state = null;
        TryDelete(_stateFile);
        _activeSignal?.Dispose();
        _activeSignal = null;
        Log.Info("[dock] barre des tâches de Windows restaurée");
    }

    /// <summary>
    /// Au démarrage : si un état sauvegardé existe, l'application s'est arrêtée sans restaurer la barre des tâches
    /// (plantage, fin de tâche) : on la restaure. Renvoie vrai si une restauration a eu lieu.
    /// </summary>
    public static bool RecoverIfNeeded(string stateFile)
    {
        if (IsHeldElsewhere())
        {
            // Une autre instance en cours masque la barre des tâches : c'est à elle de la restaurer.
            return false;
        }

        var state = Load(stateFile);
        if (state is null)
        {
            return false;
        }

        Log.Warn($"[dock] la barre des tâches était encore masquée depuis {state.Since:g} : restauration");
        Restore(state.PreviousAutoHide);
        TryDelete(stateFile);
        return true;
    }

    /// <summary>Vrai si une instance en cours masque la barre des tâches (signal nommé ouvert par elle).</summary>
    public static bool IsHeldElsewhere()
    {
        if (!EventWaitHandle.TryOpenExisting(s_activeSignalName, out var other))
        {
            return false;
        }

        other.Dispose(); // jamais retenu : le signal doit disparaître avec l'instance qui l'a créé
        return true;
    }

    /// <summary>Restauration d'urgence (exception fatale) : n'utilise que le fichier d'état.</summary>
    public static void EmergencyRestore(string stateFile)
    {
        try
        {
            RecoverIfNeeded(stateFile);
        }
        catch (Exception)
        {
            // Dernier recours : rien d'autre à faire.
        }
    }

    public void Dispose()
    {
        _messages.TaskbarCreated -= OnTaskbarCreated;
        Disable();
    }

    private void OnTaskbarCreated()
    {
        if (_state is null)
        {
            return;
        }

        // Explorateur redémarré : sa nouvelle barre apparaît, on la masque de nouveau (le réglage de masquage automatique est conservé).
        AppHost.After(TimeSpan.FromSeconds(1), () =>
        {
            if (_state is not null)
            {
                WindowsTaskbar.SetAutoHide(true);
                WindowsTaskbar.SetVisible(false);
            }
        });
    }

    private static void Restore(bool previousAutoHide)
    {
        WindowsTaskbar.SetVisible(true);
        WindowsTaskbar.SetAutoHide(previousAutoHide);
    }

    private static SavedState? Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<SavedState>(File.ReadAllText(path), JsonDefaults.Files) : null;
        }
        catch (Exception ex)
        {
            Log.Warn("[dock] état de la barre des tâches illisible : " + ex.Message);
            return new SavedState { PreviousAutoHide = false, Since = DateTimeOffset.MinValue };
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Warn("[dock] suppression de l'état de la barre des tâches impossible : " + ex.Message);
        }
    }

    private sealed class SavedState
    {
        public bool PreviousAutoHide { get; set; }

        public DateTimeOffset Since { get; set; }
    }
}
