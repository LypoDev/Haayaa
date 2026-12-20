using System.Text.RegularExpressions;
using Haayaa.Core.Permissions;

namespace Haayaa.Core.Widgets;

/// <summary>Résultat de validation d'un manifest.</summary>
public sealed class ManifestValidationResult
{
    public List<string> Errors { get; } = new();

    public List<string> Warnings { get; } = new();

    public bool IsValid => Errors.Count == 0;
}

/// <summary>Valide (et normalise) un manifest de widget.</summary>
public static partial class ManifestValidator
{
    public const double MinDimension = 40;
    public const double MaxDimension = 4000;

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9._-]{1,62})[a-z0-9]$")]
    private static partial Regex IdRegex();

    [GeneratedRegex(@"^\d+\.\d+(\.\d+)?([-+][0-9A-Za-z.-]+)?$")]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"^(\*\.)?[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)*(:\d{1,5})?$")]
    private static partial Regex HostRegex();

    /// <summary>
    /// Valide le manifest. Si <paramref name="packageRoot"/> est fourni, vérifie aussi l'existence de la page d'entrée.
    /// Normalise au passage la liste des permissions (doublons et permissions inconnues retirés).
    /// </summary>
    public static ManifestValidationResult Validate(WidgetManifest? manifest, string? packageRoot = null)
    {
        var r = new ManifestValidationResult();
        if (manifest is null)
        {
            r.Errors.Add("manifest.json vide ou illisible.");
            return r;
        }

        manifest.Id = (manifest.Id ?? string.Empty).Trim();
        if (!IdRegex().IsMatch(manifest.Id))
        {
            r.Errors.Add("« id » invalide : 3 à 64 caractères parmi a-z, 0-9, « . », « _ », « - » (ex. « monauteur.horloge »).");
        }

        manifest.Name = (manifest.Name ?? string.Empty).Trim();
        if (manifest.Name.Length == 0 || manifest.Name.Length > 64)
        {
            r.Errors.Add("« name » est obligatoire (64 caractères maximum).");
        }

        manifest.Version = (manifest.Version ?? string.Empty).Trim();
        if (!VersionRegex().IsMatch(manifest.Version))
        {
            r.Errors.Add("« version » invalide (format attendu : 1.0.0).");
        }

        manifest.Entry = string.IsNullOrWhiteSpace(manifest.Entry) ? "index.html" : manifest.Entry.Trim().Replace('\\', '/');
        if (manifest.Entry.StartsWith('/') || manifest.Entry.Contains("..", StringComparison.Ordinal) || manifest.Entry.Contains(':'))
        {
            r.Errors.Add("« entry » doit être un chemin relatif au dossier du widget.");
        }
        else if (packageRoot is not null && !File.Exists(Path.Combine(packageRoot, manifest.Entry.Replace('/', Path.DirectorySeparatorChar))))
        {
            r.Errors.Add($"La page d'entrée « {manifest.Entry} » est introuvable.");
        }

        if (manifest.Icon is not null && (manifest.Icon.Contains("..", StringComparison.Ordinal) || manifest.Icon.StartsWith('/')))
        {
            r.Warnings.Add("« icon » ignorée : chemin invalide.");
            manifest.Icon = null;
        }

        ValidateSize(manifest.DefaultSize, "defaultSize", r, required: true);
        ValidateSize(manifest.MinSize, "minSize", r, required: false);
        ValidateSize(manifest.MaxSize, "maxSize", r, required: false);

        if (r.IsValid)
        {
            var min = manifest.EffectiveMinSize;
            var max = manifest.EffectiveMaxSize;
            if (min.Width > max.Width || min.Height > max.Height)
            {
                r.Errors.Add("« minSize » doit être inférieure ou égale à « maxSize ».");
            }
            else if (manifest.DefaultSize.Width < min.Width || manifest.DefaultSize.Height < min.Height ||
                     manifest.DefaultSize.Width > max.Width || manifest.DefaultSize.Height > max.Height)
            {
                r.Errors.Add("« defaultSize » doit être comprise entre « minSize » et « maxSize ».");
            }
        }

        var normalized = new List<string>();
        foreach (var p in manifest.Permissions ?? new List<string>())
        {
            var perm = (p ?? string.Empty).Trim();
            if (!WidgetPermissions.IsKnown(perm))
            {
                r.Warnings.Add($"Permission inconnue ignorée : « {perm} ».");
                continue;
            }

            if (!normalized.Contains(perm))
            {
                normalized.Add(perm);
            }
        }

        manifest.Permissions = normalized;

        if (manifest.NetworkHosts is { Count: > 0 })
        {
            if (!manifest.Requests(WidgetPermissions.Network))
            {
                r.Warnings.Add("« networkHosts » ignoré : la permission « network » n'est pas demandée.");
                manifest.NetworkHosts = null;
            }
            else
            {
                var hosts = new List<string>();
                foreach (var h in manifest.NetworkHosts)
                {
                    var host = (h ?? string.Empty).Trim().ToLowerInvariant();
                    if (HostRegex().IsMatch(host))
                    {
                        hosts.Add(host);
                    }
                    else
                    {
                        r.Errors.Add($"Hôte réseau invalide : « {h} ».");
                    }
                }

                manifest.NetworkHosts = hosts;
            }
        }

        if (!string.IsNullOrWhiteSpace(manifest.MinAppVersion) &&
            Version.TryParse(manifest.MinAppVersion, out var required) &&
            Version.TryParse(AppInfo.Version, out var current) && required > current)
        {
            r.Errors.Add($"Ce widget nécessite {AppInfo.DisplayName} {manifest.MinAppVersion} ou plus récent.");
        }

        return r;
    }

    private static void ValidateSize(WidgetSize? size, string name, ManifestValidationResult r, bool required)
    {
        if (size is null)
        {
            if (required)
            {
                r.Errors.Add($"« {name} » est obligatoire.");
            }

            return;
        }

        if (double.IsNaN(size.Width) || double.IsNaN(size.Height) ||
            size.Width < MinDimension || size.Height < MinDimension ||
            size.Width > MaxDimension || size.Height > MaxDimension)
        {
            r.Errors.Add($"« {name} » doit avoir une largeur et une hauteur entre {MinDimension} et {MaxDimension}.");
        }
    }
}
