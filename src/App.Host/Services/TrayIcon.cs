using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Haayaa.Core;
using Haayaa.Native.Interop;
using Haayaa.Native.Shell;
using Haayaa.Native.Windows;

namespace Haayaa.Host.Services;

/// <summary>
/// Icône de la zone de notification avec son menu (WPF). Le menu est reconstruit à chaque ouverture
/// par <see cref="MenuFactory"/> pour refléter l'état courant.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIconNative _icon;
    private readonly MessageWindow _window;
    private ContextMenu? _openMenu;

    public TrayIcon(MessageWindow window, string iconPath)
    {
        _window = window;
        _icon = new NotifyIconNative(window, iconPath, AppInfo.DisplayName);
        _icon.Activated += OnActivated;
    }

    /// <summary>Construit le menu contextuel.</summary>
    public Func<ContextMenu>? MenuFactory { get; set; }

    /// <summary>Clic gauche sur l'icône.</summary>
    public event Action? LeftClicked;

    /// <summary>Clic sur une notification affichée par l'application.</summary>
    public event Action? BalloonClicked;

    public void Show() => _icon.Show();

    /// <summary>Inscrit de nouveau l'icône (nouvelle zone de notification, celle du dock).</summary>
    public void Reannounce() => _icon.Reannounce();

    public void SetTooltip(string text) => _icon.SetTooltip(text);

    public bool ShowNotification(string title, string text) => _icon.ShowBalloon(title, text);

    private void OnActivated(NotifyIconEvent evt, POINT anchor)
    {
        switch (evt)
        {
            case NotifyIconEvent.ContextMenu:
                ShowMenu();
                break;
            case NotifyIconEvent.LeftClick:
            case NotifyIconEvent.DoubleClick:
                LeftClicked?.Invoke();
                break;
            case NotifyIconEvent.BalloonClicked:
                BalloonClicked?.Invoke();
                break;
        }
    }

    /// <summary>Affiche le menu au niveau du curseur.</summary>
    public void ShowMenu()
    {
        if (MenuFactory is null)
        {
            return;
        }

        if (_openMenu is { IsOpen: true })
        {
            _openMenu.IsOpen = false;
        }

        var menu = MenuFactory();
        menu.Placement = PlacementMode.MousePoint;
        menu.StaysOpen = false;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openMenu, menu))
            {
                _openMenu = null;
            }
        };
        menu.Opened += (_, _) =>
        {
            // Le menu doit avoir le focus pour se fermer quand on clique ailleurs et pour la navigation au clavier.
            if (PresentationSource.FromVisual(menu) is System.Windows.Interop.HwndSource source)
            {
                User32.SetForegroundWindow(source.Handle);
            }

            menu.Focus();
            Keyboard.Focus(menu);
        };

        // L'application doit être au premier plan (sinon le menu ne se ferme pas au clic extérieur).
        User32.SetForegroundWindow(_window.Handle);
        _openMenu = menu;
        menu.IsOpen = true;
    }

    public void Dispose()
    {
        if (_openMenu is { IsOpen: true })
        {
            _openMenu.IsOpen = false;
        }

        _icon.Dispose();
    }
}
