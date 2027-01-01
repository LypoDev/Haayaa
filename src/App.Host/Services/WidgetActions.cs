using System.Diagnostics;
using System.Windows;
using Haayaa.Core;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Permissions;
using Haayaa.Core.Widgets;
using Haayaa.Host.UI;
using Haayaa.Host.Widgets;
using Microsoft.Win32;

namespace Haayaa.Host.Services;

/// <summary>
/// Actions utilisateur sur les widgets installés : installation (dossier ou .zip) avec la boîte de dialogue
/// des permissions, modification des permissions, désinstallation.
/// </summary>
public sealed class WidgetActions
{
    private readonly WidgetCatalog _catalog;
    private readonly WidgetInstaller _installer;
    private readonly PermissionService _permissions;
    private readonly WidgetManager _widgets;

    public WidgetActions(WidgetCatalog catalog, WidgetInstaller installer, PermissionService permissions, WidgetManager widgets)
    {
        _catalog = catalog;
        _installer = installer;
        _permissions = permissions;
        _widgets = widgets;
    }

    /// <summary>Un widget vient d'être installé (identifiant).</summary>
    public event Action<WidgetPackage>? Installed;

    /// <summary>Un widget vient d'être désinstallé.</summary>
    public event Action<WidgetPackage>? Uninstalled;

    /// <summary>
    /// Demande à l'utilisateur de choisir un widget (archive .zip ou manifest.json d'un dossier), puis l'installe.
    /// Renvoie le paquet installé, ou null si l'opération a été annulée ou a échoué.
    /// </summary>
    public WidgetPackage? InstallInteractive(Window? owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Installer un widget",
            Filter = "Widget (archive .zip ou manifest.json)|*.zip;manifest.json|Archive de widget (*.zip)|*.zip|Manifeste de widget|manifest.json",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(owner) != true)
        {
            return null;
        }

        return InstallFrom(dialog.FileName, owner);
    }

    /// <summary>Installe un widget depuis un dossier, un manifest.json ou une archive .zip, après confirmation.</summary>
    public WidgetPackage? InstallFrom(string source, Window? owner) => Install(source, owner, gallery: null, silent: false);

    /// <summary>
    /// Installe ou met à jour un widget de la galerie, depuis son archive vérifiée. Une mise à jour qui ne demande pas de
    /// nouvelle autorisation se passe de confirmation. En silence (mise à jour automatique), aucune fenêtre ne s'ouvre :
    /// s'il en faut une, rien n'est installé.
    /// </summary>
    public WidgetPackage? InstallFromGallery(string archive, GalleryWidget widget, Window? owner, bool silent) =>
        Install(archive, owner, widget, silent);

    private WidgetPackage? Install(string source, Window? owner, GalleryWidget? gallery, bool silent)
    {
        StagedWidget staged;
        try
        {
            staged = _installer.Stage(source);
            if (gallery is not null && (staged.Package.Id != gallery.Id || staged.Package.Manifest.Version != gallery.Manifest.Version))
            {
                staged.Dispose();
                throw new WidgetPackageException("L'archive ne contient pas le widget annoncé.");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[installation] {source} refusé", ex);
            if (!silent)
            {
                MessageBox.Show($"Ce widget ne peut pas être installé :\n\n{ex.Message}",
                    AppInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            return null;
        }

        using (staged)
        {
            if (staged.Existing is { IsBuiltIn: true })
            {
                MessageBox.Show($"« {staged.Package.Manifest.Name} » porte l'identifiant d'un widget intégré ({staged.Package.Id}) et ne peut pas le remplacer.",
                    AppInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            var current = _permissions.HasDecisions(staged.Package.Id) ? CurrentDecisions(staged.Package.Manifest) : null;
            IReadOnlyDictionary<string, bool> decisions;
            if (gallery is not null && staged.Existing is not null && current is not null && !AsksForMore(staged.Package.Manifest))
            {
                decisions = current;
            }
            else if (silent)
            {
                Log.Info($"[installation] {staged.Package} demande une nouvelle autorisation : mise à jour à confirmer dans les réglages");
                return null;
            }
            else
            {
                var dialog = new PermissionDialog(staged.Package, isInstall: true, current, staged.Existing);
                if (owner is { IsVisible: true })
                {
                    dialog.Owner = owner;
                    dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                }

                if (dialog.ShowDialog() != true)
                {
                    Log.Info($"[installation] {staged.Package.Id} : installation annulée par l'utilisateur");
                    return null;
                }

                decisions = dialog.Decisions;
            }

            try
            {
                // Décisions d'abord : le widget démarre aussitôt installé.
                _permissions.SetDecisions(staged.Package.Id, decisions);
                var installed = _installer.Commit(staged, fromGallery: gallery is not null);
                Log.Info($"[installation] {installed} installé ; permissions : " +
                         string.Join(", ", decisions.Select(d => $"{d.Key}={(d.Value ? "oui" : "non")}")));
                Installed?.Invoke(installed);
                return installed;
            }
            catch (Exception ex)
            {
                Log.Error($"[installation] {staged.Package.Id} : échec", ex);
                if (!silent)
                {
                    MessageBox.Show($"L'installation a échoué :\n\n{ex.Message}", AppInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Error);
                }

                return null;
            }
        }
    }

    /// <summary>
    /// Avant d'ajouter un widget tiers jamais autorisé (copié à la main dans le dossier des widgets),
    /// demande les permissions. Renvoie false si l'utilisateur annule.
    /// </summary>
    public bool EnsurePermissions(WidgetPackage package, Window? owner)
    {
        if (package.IsBuiltIn || _permissions.HasDecisions(package.Id) || !package.Manifest.Permissions.Any(WidgetPermissions.IsKnown))
        {
            return true;
        }

        return EditPermissions(package, owner, firstTime: true);
    }

    /// <summary>Boîte de dialogue des permissions d'un widget installé. Renvoie true si l'utilisateur a validé.</summary>
    public bool EditPermissions(WidgetPackage package, Window? owner, bool firstTime = false)
    {
        var current = _permissions.HasDecisions(package.Id) ? CurrentDecisions(package.Manifest) : null;
        var dialog = new PermissionDialog(package, isInstall: firstTime, current);
        if (owner is { IsVisible: true })
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        _permissions.SetDecisions(package.Id, dialog.Decisions);
        return true;
    }

    /// <summary>Désinstalle un widget tiers (ses instances sont retirées du bureau).</summary>
    public bool Uninstall(WidgetPackage package, Window? owner)
    {
        if (package.IsBuiltIn)
        {
            return false;
        }

        var count = _widgets.CountInstances(package.Id);
        var text = $"Désinstaller « {package.Manifest.Name} » ?" +
                   (count > 0 ? $"\n\nIl sera retiré du bureau ({count} exemplaire{(count > 1 ? "s" : string.Empty)}) et ses données seront supprimées." : string.Empty);
        var result = owner is null
            ? MessageBox.Show(text, AppInfo.DisplayName, MessageBoxButton.OKCancel, MessageBoxImage.Question)
            : MessageBox.Show(owner, text, AppInfo.DisplayName, MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (result != MessageBoxResult.OK)
        {
            return false;
        }

        try
        {
            _installer.Uninstall(package.Id);
            _permissions.Forget(package.Id);
            Log.Info($"[installation] {package} désinstallé");
            Uninstalled?.Invoke(package);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"[installation] désinstallation de {package.Id} impossible", ex);
            MessageBox.Show($"La désinstallation a échoué :\n\n{ex.Message}", AppInfo.DisplayName, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    public void OpenUserWidgetsFolder()
    {
        try
        {
            Directory.CreateDirectory(_catalog.UserWidgetsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_catalog.UserWidgetsDir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("Ouverture du dossier des widgets impossible", ex);
        }
    }

    /// <summary>Ce widget demande-t-il une permission sur laquelle l'utilisateur ne s'est pas encore prononcé ?</summary>
    public bool AsksForMore(WidgetManifest manifest) => manifest.Permissions.Any(p => _permissions.GetDecision(manifest.Id, p) is null);

    private Dictionary<string, bool> CurrentDecisions(WidgetManifest manifest) =>
        _permissions.Describe(manifest).ToDictionary(d => d.Info.Id, d => d.Granted, StringComparer.Ordinal);
}
