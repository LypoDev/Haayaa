using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Haayaa.Core.Diagnostics;
using Haayaa.Native.Interop;
using Haayaa.Native.Windows;

namespace Haayaa.Host.Dock;

/// <summary>
/// Ouvre les menus et les panneaux du dock, et donne au dock le premier plan tant que l'un d'eux est ouvert.
/// <para>
/// Un clic sur le dock laisse au premier plan l'application en cours. Windows ne signale alors à Haayaa ni les clics
/// faits ailleurs, ni les touches : un menu ouvert ainsi ne se fermait plus. Le premier plan va au dock, et non au menu
/// comme dans <see cref="Services.TrayIcon"/> : le dock, lui, reste affiché, et peut le rendre dès le début de la
/// fermeture, sans attendre la fin du fondu. Vérifié avec de vrais clics par tests/App.TrayMenu.Check.
/// </para>
/// </summary>
public sealed class DockPopups
{
    private readonly Window _dock;
    private FrameworkElement? _open;
    private IntPtr _previous;

    public DockPopups(Window dock)
    {
        _dock = dock;

        // Windows active parfois le dock de lui-même, quand une autre fenêtre de Haayaa (lanceur) se ferme.
        dock.Activated += (_, _) => GiveBackLater();
        dock.Deactivated += (_, _) =>
        {
            _previous = IntPtr.Zero;

            // Une autre fenêtre de Haayaa passe devant (lanceur ouvert par la touche Windows) : le panneau, lui, resterait.
            if (_open is Popup)
            {
                Close();
            }
        };
    }

    /// <summary>Vrai tant qu'un menu ou un panneau est ouvert.</summary>
    public bool IsOpen => _open is not null;

    private IntPtr Handle => new WindowInteropHelper(_dock).Handle;

    /// <summary>Ouvre un menu (ContextMenu) ou un panneau (Popup).</summary>
    /// <param name="closing">Appelé au début de la fermeture ; l'événement Closed n'arrive qu'après le fondu.</param>
    public void Open(FrameworkElement popup, Action? closing = null)
    {
        TakeForeground();
        _open = popup;
        var isOpen = DependencyPropertyDescriptor.FromProperty(Popup.IsOpenProperty, popup.GetType());
        isOpen.AddValueChanged(popup, OnIsOpenChanged);
        ComponentDispatcher.ThreadFilterMessage += OnThreadMessage;
        popup.SetValue(Popup.IsOpenProperty, true);

        void OnIsOpenChanged(object? sender, EventArgs e)
        {
            if (popup.GetValue(Popup.IsOpenProperty) is true)
            {
                return;
            }

            isOpen.RemoveValueChanged(popup, OnIsOpenChanged);
            ComponentDispatcher.ThreadFilterMessage -= OnThreadMessage;
            if (ReferenceEquals(_open, popup))
            {
                _open = null;
            }

            closing?.Invoke();
            if (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed)
            {
                // Fermé par un clic sur le dock, qui n'a pas encore atteint l'icône visée : rendu plus tard, le premier plan
                // annulerait ce clic.
                GiveBackForeground();
            }
            else
            {
                GiveBackLater();
            }
        }
    }

    /// <summary>Ferme le menu ou le panneau ouvert.</summary>
    public void Close() => _open?.SetCurrentValue(Popup.IsOpenProperty, false);

    /// <summary>Rend le premier plan à l'application qui l'avait, si le dock l'a encore et que plus rien n'est ouvert.</summary>
    public void GiveBackForeground()
    {
        if (_open is null && User32.GetForegroundWindow() == Handle)
        {
            Foreground.GiveBack(_previous);
        }
    }

    /// <summary>Après l'action de l'entrée choisie : tant que le dock est devant, les fenêtres qu'elle ouvre peuvent y passer.</summary>
    private void GiveBackLater() => _dock.Dispatcher.BeginInvoke(GiveBackForeground, DispatcherPriority.Loaded);

    private void TakeForeground()
    {
        var current = User32.GetForegroundWindow();
        User32.GetWindowThreadProcessId(current, out var pid);
        if (pid == (uint)Environment.ProcessId)
        {
            return; // déjà à Haayaa : au dock, ou à une fenêtre (réglages, lanceur) qui le garde
        }

        _previous = current;
        if (!Foreground.Take(Handle))
        {
            Log.Warn($"[dock] menu ouvert sans le premier plan (au premier plan : {Foreground.Describe()})");
        }
    }

    /// <summary>Échap ferme le panneau ouvert, où que soit le clavier dans Haayaa. Un menu s'en charge lui-même.</summary>
    private void OnThreadMessage(ref MSG msg, ref bool handled)
    {
        if (_open is Popup && msg.message == (int)Win32.WM_KEYDOWN && (int)msg.wParam == Win32.VK_ESCAPE)
        {
            Close();
            handled = true;
        }
    }
}
