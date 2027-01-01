<div align="center">

<img src="docs/images/logo.png" width="112" alt="Logo de Haayaa">

# Haayaa

**Un bureau vivant pour Windows.**

Des widgets interactifs posés sur le fond d'écran, un dock à la place de la barre des tâches
et un lanceur d'applications au centre de l'écran.

[![Version](https://img.shields.io/github/v/release/LypoDev/Haayaa?label=version&color=7c3aed)](https://github.com/LypoDev/Haayaa/releases/latest)
[![CI](https://github.com/LypoDev/Haayaa/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/LypoDev/Haayaa/actions/workflows/ci.yml)
[![Licence MIT](https://img.shields.io/github/license/LypoDev/Haayaa?label=licence&color=22c55e)](LICENSE)
![Windows 10 et 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4)
![.NET 10](https://img.shields.io/badge/.NET-10-512bd4)

<br>

[![Télécharger pour Windows](https://img.shields.io/badge/T%C3%A9l%C3%A9charger%20pour%20Windows-7c3aed?style=for-the-badge)](https://github.com/LypoDev/Haayaa/releases/latest/download/HaayaaApp-win-Setup.exe)

Gratuit et open source · Windows 10 et 11 (64 bits) · Mises à jour automatiques ·
[Version portable](https://github.com/LypoDev/Haayaa/releases/latest/download/HaayaaApp-win-Portable.zip)

<br>

<img src="docs/images/apercu.png" alt="Le lanceur d'applications de Haayaa et le panneau « Ajouter un widget »" width="100%">

</div>

## Fonctionnalités

### Des widgets sur le fond d'écran

- **Huit widgets intégrés**, et [d'autres à télécharger](#dautres-widgets-à-télécharger) si vous en voulez, à disposer
  librement sur chacun de vos écrans.
- **Toujours à leur place** : derrière les icônes du bureau (ou au-dessus, au choix), jamais devant vos fenêtres. Ils
  restent visibles après « Afficher le bureau » (Win+D) et gardent leur position exacte sur chaque écran, même avec
  des échelles différentes.
- **Mode édition** (Win+Maj+E, ou clic droit sur le dock) : déplacez, redimensionnez, ajoutez ou supprimez des
  widgets, alignés sur une grille magnétique. La disposition est enregistrée écran par écran.
- **Interactifs** : cochez une tâche, lancez un minuteur ou mettez la musique en pause, directement sur le bureau.

<img src="docs/images/widgets.png" alt="Six widgets de Haayaa en thème sombre : horloge, moniteur système, calendrier, minuteur, météo et tâches" width="100%">

| Widget | Ce qu'il affiche |
|---|---|
| Horloge | L'heure en grand, analogique ou numérique, avec d'autres fuseaux horaires à côté |
| Météo | Conditions actuelles et prévisions sur 5 jours, pour la ville de votre choix |
| Calendrier | Le mois en cours, avec les numéros de semaine, les jours fériés français et les événements de vos agendas (Google, Outlook, iCloud…) |
| Moniteur système | Processeur, mémoire, carte graphique, disques et réseau en temps réel, avec mini-graphiques |
| Minuteur | Minuteur, chronomètre avec tours et Pomodoro, avec une notification à la fin |
| Tâches | Une liste de tâches à cocher, à filtrer et à réordonner par glisser-déposer |
| Note rapide | Des pense-bêtes enregistrés automatiquement, autant que nécessaire |
| Lecteur média | Le titre en cours (Spotify, navigateur…), sa pochette et ses commandes |

#### D'autres widgets à télécharger

Dans « Ajouter un widget » ou Réglages › Widgets, l'onglet **Disponibles** propose des widgets qui ne sont pas livrés avec
Haayaa. Vous installez ceux qui vous plaisent, Haayaa les tient à jour.

| Widget | Ce qu'il affiche |
|---|---|
| Philips Hue | Vos lumières, pièce par pièce : allumage, luminosité, scènes, et synchronisation avec la musique, les jeux ou les vidéos (application Hue Sync) |

### Un dock à la place de la barre des tâches

- **Tout l'essentiel** : applications épinglées et ouvertes, horloge et notifications, réseau, son, batterie et
  applications en arrière-plan, avec leurs panneaux de réglage rapide.
- **Un lanceur d'applications** au centre de l'écran : un accueil organisé en groupes, toutes vos applications et une
  recherche instantanée. La touche Windows l'ouvre directement.
- **Discret** : en bas, à gauche ou à droite de l'écran, il se cache devant les fenêtres agrandies et peut se masquer
  automatiquement.
- **Réversible** : la barre des tâches de Windows revient dès que Haayaa se ferme, même s'il est arrêté brutalement.

### À votre image

Thème clair ou sombre (ou celui de Windows), couleur d'accent, effet de verre, ombre, opacité et arrondi des cartes, et
même des couleurs tirées de votre fond d'écran.

### Sûr et léger

- **Chaque widget est isolé** dans sa propre vue web, avec des autorisations que vous accordez une par une. Sans
  autorisation, un widget n'a accès ni à Internet, ni à vos fichiers.
- **Aucune télémétrie, aucun compte.**
- **Léger** : environ 0,05 % du processeur au repos, et environ 280 Mo de mémoire vive en utilisation normale (de 200 à
  370 Mo), avec cinq widgets, le dock et le lanceur.

### Extensible

Un widget, c'est une petite page HTML, CSS et JavaScript. [Créez le vôtre](docs/guide-widgets.md), puis installez-le
depuis son dossier ou une archive `.zip`. Pour essayer, téléchargez le
[widget d'exemple](https://github.com/LypoDev/Haayaa/releases/latest/download/widget-exemple-compteur.zip) (un
compteur) et installez-le depuis Réglages › Widgets.

## Captures d'écran

<table>
  <tr>
    <td width="50%"><img src="docs/images/reglages-apparence.png" alt="Réglages d'apparence de Haayaa"></td>
    <td width="50%"><img src="docs/images/reglages-dock.png" alt="Réglages du dock de Haayaa"></td>
  </tr>
  <tr>
    <td align="center"><b>Apparence</b> : thème, couleur d'accent, effet de verre</td>
    <td align="center"><b>Dock</b> : barre des tâches, lanceur, touche Windows</td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/images/reglages-widgets.png" alt="Liste des widgets installés et de leurs autorisations"></td>
    <td width="50%"><img src="docs/images/reglages-mode-edition.png" alt="Réglages du mode édition de Haayaa"></td>
  </tr>
  <tr>
    <td align="center"><b>Widgets</b> : les autorisations de chacun</td>
    <td align="center"><b>Mode édition</b> : raccourci et grille magnétique</td>
  </tr>
</table>

## Installation

1. Téléchargez
   **[HaayaaApp-win-Setup.exe](https://github.com/LypoDev/Haayaa/releases/latest/download/HaayaaApp-win-Setup.exe)**.
2. Lancez-le : Haayaa s'installe pour votre compte, sans droits administrateur, puis démarre.

> [!NOTE]
> Haayaa n'est pas encore signé numériquement : au premier lancement, Windows peut afficher « Windows a protégé votre
> ordinateur ». Cliquez sur **Informations complémentaires**, puis sur **Exécuter quand même**. L'installateur est
> construit par GitHub Actions à partir de ce dépôt : voir la [Code signing policy](CODE_SIGNING_POLICY.md).

Vous préférez ne rien installer ? Téléchargez la
[version portable](https://github.com/LypoDev/Haayaa/releases/latest/download/HaayaaApp-win-Portable.zip),
extrayez-la où vous voulez et lancez `Haayaa.exe`.

**Configuration requise** : Windows 10 (version 2004 ou plus récente) ou Windows 11, en 64 bits. Rien d'autre à
installer : .NET est inclus, et l'installateur ajoute le runtime WebView2 s'il manque (il est déjà présent sur
Windows 11).

## Prise en main

Au premier lancement, six widgets sont disposés sur l'écran principal et le dock remplace la barre des tâches. Un écran
d'accueil vous laisse choisir d'emblée : dock, touche Windows, démarrage avec Windows, mises à jour et météo en ligne
(il se rouvre depuis Réglages › À propos).

| Pour… | Faites… |
|---|---|
| Ouvrir les réglages | Cliquez sur l'icône de Haayaa dans la zone de notification (clic droit : menu) |
| Ajouter, déplacer ou supprimer des widgets | Win+Maj+E (ou clic droit sur le dock › Mode édition des widgets) |
| Ouvrir le lanceur d'applications | Touche Windows, ou bouton Démarrer du dock |
| Voir vos agendas dans le Calendrier | Réglages › Agendas : collez le lien iCal de l'agenda, ou importez un fichier .ics |
| Télécharger d'autres widgets | « Ajouter un widget » ou Réglages › Widgets, onglet « Disponibles » |
| Piloter vos lumières Philips Hue | Installez le widget Philips Hue (onglet « Disponibles »), cliquez sur Scènes › « Relier le pont », puis appuyez sur le bouton du pont |
| Retrouver la barre des tâches de Windows | Réglages › Dock › Remplacer la barre des tâches |

## Mises à jour

Haayaa se met à jour tout seul : il cherche les nouvelles versions peu après son démarrage puis toutes les 12 heures,
les télécharge en arrière-plan et les installe au démarrage suivant. Seules les modifications sont téléchargées : 0,4 Mo
pour passer de la 0.1.0 à la 0.1.1. Pour vérifier ou installer tout de suite, ou pour désactiver la recherche
automatique : Réglages › À propos. Le détail de chaque version est dans les
[notes de version](https://github.com/LypoDev/Haayaa/releases).

## Désinstallation

Paramètres de Windows › Applications › Applications installées › Haayaa › Désinstaller. Haayaa se ferme, la barre des
tâches de Windows est rétablie et le lancement avec Windows est retiré. Vos réglages et vos widgets restent dans
`%AppData%\Haayaa` (journaux et caches dans `%LocalAppData%\Haayaa`) : supprimez ces deux dossiers pour tout effacer.

## Vie privée

Haayaa ne collecte aucune donnée : pas de télémétrie, pas de compte. Il ne se connecte qu'à GitHub, pour les mises à
jour et les widgets à télécharger, à Open-Meteo, pour le widget Météo (la ville que vous choisissez), aux liens des
agendas que vous ajoutez et, si vous le reliez, à votre pont Philips Hue ; les mises à jour et la météo se coupent dès
l'écran d'accueil. Un widget n'accède à Internet que si vous l'y autorisez. Le détail de chaque connexion est dans la
[Code signing policy](CODE_SIGNING_POLICY.md).

## Bon à savoir

- Le dock s'affiche sur l'écran principal uniquement.
- Quand la fenêtre active appartient à une application lancée en administrateur, la touche Windows ouvre le menu
  Démarrer de Windows : Windows ne transmet pas ses touches à un programme non élevé.
- Haayaa est développé et testé sous Windows 11. Sous Windows 10, il est moins éprouvé : vos retours sont les
  bienvenus.

## Pour les développeurs

Prérequis : [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0), Windows 10 ou 11 en 64 bits.

```powershell
git clone https://github.com/LypoDev/Haayaa.git
cd Haayaa
dotnet build Haayaa.sln
dotnet run --project src/App.Host
```

- [Documentation technique](docs/README.md) : fonctionnement, options, dépannage
- [Créer un widget](docs/guide-widgets.md) : manifeste, API, autorisations
- [Publier une version](docs/README.md#publier-une-version) et [maintenance](docs/MAINTENANCE.md)

## Contribuer

Une idée, un bug ? [Ouvrez une issue](https://github.com/LypoDev/Haayaa/issues). Les pull requests sont les
bienvenues : chaque proposition est compilée et testée automatiquement.

## Code signing policy

Les versions sont construites par GitHub Actions à partir de ce dépôt, et approuvées une à une par le mainteneur. La
[Code signing policy](CODE_SIGNING_POLICY.md) décrit qui construit, relit et approuve les versions, ce que Haayaa
change sur l'ordinateur et tout ce qu'il échange avec Internet.

## Licence

Haayaa est distribué sous [licence MIT](LICENSE). Les composants tiers livrés avec l'application gardent leurs propres
licences : voir [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
