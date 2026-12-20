# Haayaa

Bureau vivant pour Windows 10 et 11 : des widgets interactifs affichés **sur le fond d'écran, derrière les
fenêtres**, et un **dock qui remplace la barre des tâches** (lanceur d'applications au centre de l'écran, réseau, son,
batterie, applications en arrière-plan).

- 8 widgets intégrés : horloge, moniteur système, calendrier, minuteur/chronomètre/Pomodoro, tâches, météo, notes,
  lecteur multimédia.
- Widgets en HTML/CSS/JS, chacun dans son propre WebView2 isolé, avec des permissions accordées une par une.
- Mode édition (Ctrl+Alt+E), grille magnétique, disposition enregistrée par écran, multi-écran et DPI par écran.
- La touche Windows ouvre le lanceur de Haayaa (désactivable).

## Installation

1. Téléchargez **`HaayaaApp-win-Setup.exe`** depuis la
   [dernière version publiée](https://github.com/LypoDev/Haayaa/releases/latest).
2. Lancez-le : Haayaa s'installe pour votre compte, sans droits administrateur (dans `%LocalAppData%\HaayaaApp`),
   ajoute ses raccourcis (Bureau et menu Démarrer) puis démarre.

**Avertissement SmartScreen** : Haayaa n'est pas signé numériquement, Windows peut donc afficher « Windows a protégé
votre ordinateur » au lancement de l'installateur. Cliquez sur **Informations complémentaires** puis **Exécuter quand
même**. L'installateur est construit par GitHub Actions à partir de ce dépôt (voir l'onglet *Actions*).

Version portable : `HaayaaApp-win-Portable.zip`, à extraire dans un dossier de votre choix, puis lancer `Haayaa.exe`.

Configuration requise : Windows 10 (version 2004 ou plus récente) ou Windows 11, 64 bits. Rien d'autre à installer :
.NET est inclus, et le runtime WebView2 (présent sur Windows 11) est installé par l'installateur s'il manque.

## Premiers pas

- Au premier lancement, six widgets sont disposés sur l'écran principal et le dock remplace la barre des tâches
  (désactivable dans Réglages › Dock ; la barre de Windows revient dès que Haayaa se ferme).
- Clic sur l'icône de Haayaa dans la zone de notification : réglages. Clic droit : menu.
- **Ctrl+Alt+E** : mode édition, pour déplacer, redimensionner, ajouter ou supprimer des widgets.

## Mises à jour

Haayaa vérifie les nouvelles versions deux minutes après son démarrage puis toutes les 12 heures, les télécharge en
arrière-plan et les installe au démarrage suivant. Dans Réglages › À propos : vérifier maintenant, installer tout de
suite (« Redémarrer et installer »), ou désactiver la recherche automatique.

## Désinstallation

Paramètres Windows › Applications › Applications installées › Haayaa › Désinstaller. Haayaa est fermé, la barre des
tâches de Windows rétablie et le lancement avec Windows retiré. Vos réglages et vos widgets restent dans
`%AppData%\Haayaa` (journaux et caches dans `%LocalAppData%\Haayaa`) : supprimez ces deux dossiers pour tout effacer.

## Vie privée

Haayaa ne collecte aucune donnée et n'a pas de télémétrie. Il ne se connecte qu'à GitHub pour les mises à jour (liste
des versions publiées et téléchargement, désactivable) et à Open-Meteo pour le widget Météo (coordonnées de la ville
choisie). Un widget n'accède au réseau qu'avec une permission que vous accordez.

## Compiler depuis les sources

Prérequis : [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0), Windows 10 ou 11 en 64 bits.

```powershell
dotnet build Haayaa.sln
dotnet run --project src/App.Host
```

Construire l'installateur (dans `artifacts\Releases`) : `./build/package.ps1`. Publier une version : envoyer une
étiquette `vX.Y.Z` (voir [Publier une version](docs/README.md#publier-une-version)).

Documentation : [docs/README.md](docs/README.md) · Créer un widget : [docs/guide-widgets.md](docs/guide-widgets.md) ·
Maintenance : [docs/MAINTENANCE.md](docs/MAINTENANCE.md) · Composants tiers : [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

## Licence

Haayaa est distribué sous [licence MIT](LICENSE). Les composants tiers livrés avec l'application gardent leurs propres
licences : voir [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
