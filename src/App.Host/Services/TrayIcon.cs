using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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
    /// <summary>Un menu refermé plus vite que cela, sans choix de l'utilisateur, l'a été par Windows.</summary>
    private const int ClosedTooSoonMs = 400;

    /// <summary>Attente maximale de la fermeture du volet « icônes cachées » de Windows.</summary>
    private const int OverflowWaitMs = 700;

    private readonly NotifyIconNative _icon;
    private readonly MessageWindow _window;
    private ContextMenu? _openMenu;
    private int _menuRequest;
    private bool _closingMenu;
    private bool _disposed;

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
    public void ShowMenu() => _ = ShowMenuAsync(retry: true);

    /// <summary>
    /// Ouvre le menu. Un menu WPF ne garde la souris, et ne se referme au clic extérieur, que si Haayaa est au premier
    /// plan : celui-ci est pris d'abord (Windows l'accorde à l'application dont on vient de cliquer l'icône).
    /// <para>
    /// Icône dans le volet « icônes cachées » de la barre des tâches de Windows : ce volet se referme dès que Haayaa
    /// passe au premier plan, et l'Explorateur peut alors reprendre le premier plan, ce qui refermait aussitôt un menu
    /// déjà ouvert. Le menu attend donc la fermeture du volet. Filet de sécurité : un menu refermé par Windows avant
    /// toute action de l'utilisateur est rouvert une fois.
    /// </para>
    /// </summary>
    private async Task ShowMenuAsync(bool retry)
    {
        try
        {
            if (MenuFactory is null || _disposed)
            {
                return;
            }

            var request = ++_menuRequest;
            CloseMenu();
            var foreground = Foreground.Take(_window.Handle);

            if (WindowsTaskbar.IsOverflowOpen())
            {
                var waited = Stopwatch.StartNew();
                while (WindowsTaskbar.IsOverflowOpen() && waited.ElapsedMilliseconds < OverflowWaitMs)
                {
                    await Task.Delay(20);
                }

                await Task.Delay(50); // l'Explorateur finit de fermer le volet (premier plan compris)
                if (request != _menuRequest || _disposed)
                {
                    return;
                }

                foreground = Foreground.Take(_window.Handle);
                Log.Info($"[icône] menu demandé depuis les icônes cachées de Windows : volet fermé en {waited.ElapsedMilliseconds} ms, " +
                         $"premier plan {(foreground ? "obtenu" : "refusé")} ({Foreground.Describe()})");
            }
            else if (!foreground)
            {
                Log.Info($"[icône] premier plan refusé avant le menu (au premier plan : {Foreground.Describe()})");
            }

            OpenMenu(request, retry);
        }
        catch (Exception ex)
        {
            Log.Error("[icône] ouverture du menu impossible", ex);
        }
    }

    private void OpenMenu(int request, bool retry)
    {
        var menu = MenuFactory?.Invoke();
        if (menu is null)
        {
            return;
        }

        menu.Placement = PlacementMode.MousePoint;
        menu.StaysOpen = false;
        var openedAt = 0L;
        menu.Opened += (_, _) =>
        {
            openedAt = Environment.TickCount64;

            // Le menu lui-même au premier plan : clavier (flèches, Échap) et fermeture au clic extérieur.
            if (PresentationSource.FromVisual(menu) is HwndSource source)
            {
                Foreground.Take(source.Handle);
            }

            menu.Focus();
            Keyboard.Focus(menu);
        };
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openMenu, menu))
            {
                _openMenu = null;
            }

            // Refermé presque aussitôt alors que Haayaa n'a plus le premier plan : ce n'est ni un choix dans le menu ni
            // Échap (Haayaa garderait le premier plan), mais Windows qui l'a repris. Un seul nouvel essai.
            var lifetime = openedAt == 0 ? -1 : Environment.TickCount64 - openedAt;
            if (retry && !_closingMenu && !_disposed && request == _menuRequest &&
                lifetime is >= 0 and < ClosedTooSoonMs && !Foreground.IsOurs())
            {
                Log.Info($"[icône] menu refermé par Windows au bout de {lifetime} ms (au premier plan : {Foreground.Describe()}) : nouvel essai");
                _ = ShowMenuAsync(retry: false);
            }
        };

        _openMenu = menu;
        menu.IsOpen = true;
    }

    /// <summary>Ferme le menu ouvert (sans le rouvrir).</summary>
    private void CloseMenu()
    {
        if (_openMenu is not { IsOpen: true } menu)
        {
            return;
        }

        _closingMenu = true;
        try
        {
            menu.IsOpen = false;
        }
        finally
        {
            _closingMenu = false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _menuRequest++;
        CloseMenu();
        _icon.Dispose();
    }
}
