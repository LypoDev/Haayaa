using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Haayaa.Core;
using Haayaa.Core.Diagnostics;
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
    private ContextMenu? _openMenu;
    private bool _disposed;

    public TrayIcon(MessageWindow window, string iconPath)
    {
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
        try
        {
            CloseMenu();
            if (_disposed || MenuFactory?.Invoke() is not { } menu)
            {
                return;
            }

            menu.Placement = PlacementMode.MousePoint;
            menu.StaysOpen = false;
            menu.Opened += (_, _) => Activate(menu);
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(_openMenu, menu))
                {
                    _openMenu = null;
                }
            };
            _openMenu = menu;
            menu.IsOpen = true;
        }
        catch (Exception ex)
        {
            Log.Error("[icône] ouverture du menu impossible", ex);
        }
    }

    /// <summary>
    /// Met le menu ouvert au premier plan (Windows l'accorde à l'application dont on vient de cliquer l'icône), puis lui
    /// donne le clavier : flèches, Échap et fermeture au clic extérieur.
    /// <para>
    /// L'ordre compte : le premier plan va directement au menu, une seule fois, avant le clavier. Donné d'abord à une
    /// autre fenêtre de Haayaa (versions 0.1.0 et 0.1.1), il plaçait le clavier dans le menu dès l'ouverture ; le passage
    /// du premier plan au menu le lui retirait aussitôt, et WPF ferme un menu qui perd le clavier. Vérifié avec de vrais
    /// clics par tests/App.TrayMenu.Check.
    /// </para>
    /// </summary>
    private static void Activate(ContextMenu menu)
    {
        // Clavier déjà dans le menu : Haayaa était au premier plan, et le reprendre fermerait le menu.
        if (menu.IsKeyboardFocusWithin || PresentationSource.FromVisual(menu) is not HwndSource source)
        {
            return;
        }

        if (!Foreground.Take(source.Handle))
        {
            Log.Warn($"[icône] menu ouvert sans le premier plan (au premier plan : {Foreground.Describe()})");
        }

        menu.Focus();
    }

    private void CloseMenu()
    {
        if (_openMenu is { IsOpen: true } menu)
        {
            menu.IsOpen = false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        CloseMenu();
        _icon.Dispose();
    }
}
