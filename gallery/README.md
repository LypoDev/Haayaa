# Galerie de widgets

Les widgets de ce dossier ne sont pas livrés avec Haayaa : ils apparaissent dans l'onglet **« Disponibles »** (Ajouter un
widget, ou Réglages › Widgets), et chacun télécharge ceux qui lui plaisent. Les widgets livrés avec l'application sont dans
[`widgets/`](../widgets).

## Ajouter un widget

1. Créez un dossier, par exemple `gallery/radio/`, avec son `manifest.json` et ses fichiers
   ([guide des widgets](../docs/guide-widgets.md)). Identifiant : `haayaa.radio`.
2. S'il utilise une nouveauté de Haayaa, indiquez la version nécessaire : `"minAppVersion": "0.2.0"`. Les versions plus
   anciennes le montrent sans permettre de l'installer.
3. Fusionnez dans `main`. Quelques minutes plus tard, tout le monde le voit, sans nouvelle version de Haayaa.

## Le modifier

Changez ses fichiers **et** sa `version` dans `manifest.json`, puis fusionnez. Haayaa met à jour tout seul les widgets déjà
installés, dans les 12 heures (si les mises à jour automatiques sont activées). Une version qui demande une nouvelle
autorisation attend l'accord de l'utilisateur, dans Réglages › Widgets. Sans changement de version, la vérification de la
demande de fusion échoue et rien n'est publié.

## Le retirer

Supprimez son dossier et fusionnez : il n'est plus proposé. Ceux qui l'ont installé le gardent.

## Essayer avant de publier

```powershell
./build/gallery.ps1
Haayaa.exe --gallery artifacts/gallery
```

`build/gallery.ps1` prépare une archive par widget et la liste (`index.json`, avec l'empreinte de chaque archive). Le flux
[`gallery.yml`](../.github/workflows/gallery.yml) lance ce même script et publie le résultat sur la branche `gallery`, que
Haayaa lit.
