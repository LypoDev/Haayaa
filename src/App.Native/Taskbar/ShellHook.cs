using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;
using Haayaa.Native.Windows;

namespace Haayaa.Native.Taskbar;

/// <summary>
/// Crochet shell (RegisterShellHookWindow) : notifications de création, destruction, activation,
/// changement de titre et clignotement des fenêtres d'applications — celles que gère la barre des tâches.
/// Les événements sont déclenchés sur le thread de la fenêtre de messages (thread UI).
/// </summary>
public sealed class ShellHook : IDisposable
{
    private const int HSHELL_WINDOWCREATED = 1;
    private const int HSHELL_WINDOWDESTROYED = 2;
    private const int HSHELL_WINDOWACTIVATED = 4;
    private const int HSHELL_REDRAW = 6;
    private const int HSHELL_WINDOWREPLACED = 13;
    private const int HSHELL_WINDOWREPLACING = 14;
    private const int HSHELL_MONITORCHANGED = 16;
    private const int HSHELL_HIGHBIT = 0x8000;
    private const int HSHELL_FLASH = HSHELL_REDRAW | HSHELL_HIGHBIT;
    private const int HSHELL_RUDEAPPACTIVATED = HSHELL_WINDOWACTIVATED | HSHELL_HIGHBIT;

    private readonly MessageWindow _window;
    private readonly uint _message;
    private bool _disposed;

    public ShellHook(MessageWindow window)
    {
        _window = window;
        _message = User32.RegisterWindowMessage("SHELLHOOK");
        IsRegistered = _message != 0 && User32.RegisterShellHookWindow(window.Handle);
        _window.MessageReceived += OnMessage;
        if (!IsRegistered)
        {
            Log.Warn("[dock] crochet shell indisponible : la liste des fenêtres sera actualisée périodiquement");
        }
    }

    /// <summary>Vrai si le crochet est actif.</summary>
    public bool IsRegistered { get; private set; }

    /// <summary>Réinscrit la fenêtre (après un redémarrage de l'Explorateur, qui oublie les inscriptions).</summary>
    public void Reregister()
    {
        if (_disposed || _message == 0)
        {
            return;
        }

        User32.DeregisterShellHookWindow(_window.Handle);
        IsRegistered = User32.RegisterShellHookWindow(_window.Handle);
        Log.Info($"[dock] crochet shell réinscrit : {(IsRegistered ? "oui" : "non")}");
    }

    public event Action<IntPtr>? WindowCreated;

    public event Action<IntPtr>? WindowDestroyed;

    public event Action<IntPtr>? WindowActivated;

    /// <summary>Titre ou icône modifiés.</summary>
    public event Action<IntPtr>? WindowRedraw;

    /// <summary>La fenêtre demande l'attention de l'utilisateur (clignotement).</summary>
    public event Action<IntPtr>? WindowFlash;

    /// <summary>Changement nécessitant une relecture complète (fenêtre remplacée, changement d'écran).</summary>
    public event Action? RefreshNeeded;

    private bool OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != _message || _message == 0)
        {
            return false;
        }

        var code = unchecked((int)(long)wParam);
        switch (code)
        {
            case HSHELL_WINDOWCREATED:
                WindowCreated?.Invoke(lParam);
                break;
            case HSHELL_WINDOWDESTROYED:
                WindowDestroyed?.Invoke(lParam);
                break;
            case HSHELL_WINDOWACTIVATED:
            case HSHELL_RUDEAPPACTIVATED:
                WindowActivated?.Invoke(lParam);
                break;
            case HSHELL_REDRAW:
                WindowRedraw?.Invoke(lParam);
                break;
            case HSHELL_FLASH:
                WindowFlash?.Invoke(lParam);
                break;
            case HSHELL_WINDOWREPLACED:
            case HSHELL_WINDOWREPLACING:
            case HSHELL_MONITORCHANGED:
                RefreshNeeded?.Invoke();
                break;
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _window.MessageReceived -= OnMessage;
        if (IsRegistered && _window.IsAlive)
        {
            User32.DeregisterShellHookWindow(_window.Handle);
        }
    }
}
