using System.Windows;
using System.Windows.Threading;
using Haayaa.Core;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Settings;
using Haayaa.Core.Widgets;

namespace Haayaa.Host.Services;

/// <summary>
/// Widgets disponibles dans la galerie de Haayaa : liste affichée dans « Ajouter un widget » et dans les réglages,
/// téléchargement, et mise à jour de ceux déjà installés. La galerie n'est contactée que lorsque l'utilisateur la regarde,
/// ou pour tenir à jour un widget qui en vient. Toutes les méthodes s'appellent depuis le fil de l'interface.
/// </summary>
public sealed class GalleryService : IDisposable
{
    private static readonly TimeSpan FirstUpdateDelay = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(12);

    /// <summary>Durée pendant laquelle la liste déjà téléchargée est réutilisée.</summary>
    private static readonly TimeSpan Freshness = TimeSpan.FromMinutes(10);

    private readonly WidgetGallery _gallery;
    private readonly WidgetCatalog _catalog;
    private readonly WidgetActions _actions;
    private readonly SettingsStore _settings;
    private readonly string _downloadDir;
    private readonly DispatcherTimer _timer;
    private IReadOnlyList<GalleryWidget>? _widgets;
    private DateTime _loadedAt;

    public GalleryService(WidgetGallery gallery, WidgetCatalog catalog, WidgetActions actions, SettingsStore settings, string downloadDir)
    {
        _gallery = gallery;
        _catalog = catalog;
        _actions = actions;
        _settings = settings;
        _downloadDir = downloadDir;
        _timer = new DispatcherTimer { Interval = FirstUpdateDelay };
        _timer.Tick += OnTimer;
        _catalog.Changed += RaiseChanged;
    }

    /// <summary>Liste, téléchargement ou widgets installés modifiés.</summary>
    public event Action? Changed;

    public bool IsLoading { get; private set; }

    /// <summary>Dernière erreur de chargement de la liste (null : aucune).</summary>
    public string? Error { get; private set; }

    /// <summary>Ce qu'il faut dire quand aucun widget n'est à proposer.</summary>
    public string Message => Error
                             ?? (_widgets is null ? "Recherche des widgets disponibles…" : "Vous avez déjà tous les widgets de la galerie.");

    /// <summary>Widget en cours de téléchargement ou d'installation.</summary>
    public string? InstallingId { get; private set; }

    /// <summary>Widgets de la galerie qui ne sont pas encore installés (vide tant que la liste n'est pas chargée).</summary>
    public IReadOnlyList<GalleryWidget> Available =>
        (_widgets ?? Array.Empty<GalleryWidget>()).Where(w => _catalog.Find(w.Id) is null).ToList();

    /// <summary>Version plus récente d'un widget venu de la galerie (null : il est à jour, ou la liste n'est pas chargée).</summary>
    public GalleryWidget? UpdateFor(WidgetPackage package) => package.IsFromGallery
        ? _widgets?.FirstOrDefault(w => w.Id == package.Id && w.IsSupported && w.IsNewerThan(package.Manifest))
        : null;

    /// <summary>Démarre la mise à jour automatique des widgets venus de la galerie.</summary>
    public void Start() => _timer.Start();

    /// <summary>Charge la liste, sauf si elle vient de l'être.</summary>
    public async Task LoadAsync(bool again = false)
    {
        if (IsLoading || (!again && _widgets is not null && DateTime.UtcNow - _loadedAt < Freshness))
        {
            return;
        }

        IsLoading = true;
        Error = null;
        RaiseChanged();
        try
        {
            _widgets = await Task.Run(() => _gallery.LoadAsync());
            _loadedAt = DateTime.UtcNow;
        }
        catch (WidgetGalleryException ex)
        {
            Log.Warn($"[galerie] {ex.Message} ({ex.InnerException?.Message})");
            Error = ex.Message;
        }
        finally
        {
            IsLoading = false;
            RaiseChanged();
        }
    }

    /// <summary>Télécharge un widget puis l'installe, ou le met à jour. Null si l'utilisateur renonce ou en cas d'échec (déjà expliqué).</summary>
    public async Task<WidgetPackage?> InstallAsync(GalleryWidget widget, Window? owner)
    {
        if (InstallingId is not null)
        {
            return null;
        }

        try
        {
            return await InstallAsync(widget, owner, silent: false);
        }
        catch (WidgetGalleryException ex)
        {
            Log.Warn($"[galerie] {widget.Id} : {ex.Message}", ex.InnerException);
            MessageBox.Show($"« {widget.Manifest.Name} » n'a pas pu être téléchargé.\n\n{ex.Message}",
                AppInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _catalog.Changed -= RaiseChanged;
        _gallery.Dispose();
    }

    private async Task<WidgetPackage?> InstallAsync(GalleryWidget widget, Window? owner, bool silent)
    {
        InstallingId = widget.Id;
        RaiseChanged();
        string? archive = null;
        try
        {
            archive = await Task.Run(() => _gallery.DownloadAsync(widget, _downloadDir));
            return _actions.InstallFromGallery(archive, widget, owner, silent);
        }
        finally
        {
            if (archive is not null)
            {
                File.Delete(archive);
            }

            InstallingId = null;
            RaiseChanged();
        }
    }

    /// <summary>
    /// Met à jour, sans fenêtre, les widgets venus de la galerie. Une version qui demande une nouvelle autorisation attend
    /// l'utilisateur, dans Réglages › Widgets.
    /// </summary>
    public async Task UpdateInstalledAsync()
    {
        if (InstallingId is not null || !_catalog.Packages.Any(p => p.IsFromGallery))
        {
            return;
        }

        await LoadAsync(again: true);
        foreach (var package in _catalog.Packages.Where(p => p.IsFromGallery).ToList())
        {
            if (UpdateFor(package) is { } update && !_actions.AsksForMore(update.Manifest))
            {
                await InstallAsync(update, owner: null, silent: true);
            }
        }
    }

    private async void OnTimer(object? sender, EventArgs e)
    {
        _timer.Interval = UpdateInterval;
        if (!_settings.Current.General.CheckForUpdates)
        {
            return;
        }

        try
        {
            await UpdateInstalledAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("[galerie] mise à jour automatique impossible", ex);
        }
    }

    private void RaiseChanged() => Changed?.Invoke();
}
