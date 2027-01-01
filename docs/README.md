# Haayaa — bureau vivant pour Windows

Haayaa remplace l'interface du bureau de Windows : des **widgets interactifs sur le fond d'écran**, derrière les
fenêtres normales, et un **dock qui remplace la barre des tâches** (applications, lanceur d'applications au centre de
l'écran, réseau, son, batterie et applications en arrière-plan). Chaque widget est une petite page web (HTML/CSS/JS)
exécutée dans son propre contrôle WebView2, isolé et soumis à des permissions.

- [Fonctionnalités](#fonctionnalités)
- [Prérequis](#prérequis)
- [Installation et mises à jour](#installation-et-mises-à-jour)
- [Compiler, lancer, tester](#compiler-lancer-tester)
- [Publier une version](#publier-une-version)
- [Utilisation](#utilisation)
- [Dock et barre des tâches](#dock-et-barre-des-tâches)
- [Galerie de widgets](#galerie-de-widgets)
- [Widget Philips Hue](#widget-philips-hue)
- [Fichiers et données](#fichiers-et-données)
- [Architecture](#architecture)
- [Sécurité et confidentialité](#sécurité-et-confidentialité)
- [Options de ligne de commande](#options-de-ligne-de-commande)
- [Dépannage](#dépannage)
- [Limites connues](#limites-connues)
- [Créer un widget](guide-widgets.md)
- [Maintenance](MAINTENANCE.md)

## Fonctionnalités

**Bureau vivant**
- Widgets accrochés au fond d'écran : **derrière les icônes** du bureau (par défaut) ou **au-dessus** (option).
  Ils ne passent jamais devant les fenêtres normales.
- Ils restent visibles après « Afficher le bureau » (Win+D) et se réattachent seuls si l'Explorateur redémarre.
- Multi-écran : une fenêtre hôte par écran, positions exactes même avec des échelles différentes (DPI par écran,
  Per-Monitor V2). Ajouter ou retirer un écran ne fait pas perdre la disposition : elle est retrouvée au rebranchement.

**Dock et lanceur** (activés par défaut) : le dock remplace la barre des tâches de Windows dès le lancement ; son
bouton Démarrer ouvre un lanceur d'applications centré (accueil personnalisable par groupes, liste alphabétique,
recherche). Voir [Dock et barre des tâches](#dock-et-barre-des-tâches).

**Widgets intégrés** (style commun : thème clair/sombre, coins arrondis, flou léger, ombre douce qui suit les coins,
couleurs du fond d'écran en option)

| Widget | Contenu |
|---|---|
| Horloge | Numérique ou analogique, secondes, format 12/24 h, date, fuseaux horaires supplémentaires |
| Moniteur système | Processeur (par cœur), mémoire, carte graphique, activité disque, réseau, mini-graphiques sur 60 s, volumes, batterie |
| Calendrier | Mois, numéros de semaine ISO, jours fériés français, navigation à la molette ; événements de vos agendas (lien iCal de Google Agenda, Outlook, iCloud… ou fichier .ics) : pastilles de couleur, liste du jour |
| Minuteur | Minuteur (préréglages, notification), chronomètre avec tours, Pomodoro 25/5/15 |
| Tâches | Ajout, modification, cases à cocher, filtres, réordonnancement par glisser-déposer |
| Météo | Open-Meteo (sans clé) : conditions actuelles et 5 jours, ville configurable, °C/°F |
| Note rapide | Texte enregistré automatiquement, couleurs de papier, taille du texte |
| Lecteur multimédia | Titre en cours, pochette, progression et commandes (Windows Media Session) |

D'autres widgets se téléchargent depuis la [galerie](#galerie-de-widgets), dont [Philips Hue](#widget-philips-hue).

**Mode édition** (Win+Maj+E, menu de l'icône de notification ou clic droit sur le dock) : déplacer et redimensionner
les widgets, grille magnétique, bouton supprimer, panneau « Ajouter un widget ». Hors mode édition, les widgets restent
interactifs (boutons, cases à cocher) mais ne bougent pas. La disposition est enregistrée automatiquement, écran par
écran. Un raccourci Ctrl+Alt+touche qui sert à taper un caractère avec AltGr (« € » avec AltGr+E) est refusé.

**Permissions** : à l'installation d'un widget, une boîte de dialogue liste les permissions demandées et vous
acceptez ou refusez chacune. Les choix restent modifiables dans Réglages › Widgets.

## Prérequis

- Windows 10 (version 2004 ou plus récente) ou Windows 11, x64.
- [Runtime WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) (version « Evergreen ») : déjà
  présent sur Windows 11 et sur la plupart des Windows 10. L'application affiche un message s'il manque.
- Pour compiler : [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0). Rien à installer pour exécuter
  Haayaa : l'exécutable est autonome (le runtime .NET est livré avec lui).

Aucune dépendance payante : .NET, WPF, Microsoft.Web.WebView2 et Velopack (NuGet), et les API Win32/WinRT de Windows.
Leurs licences : [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).

## Installation et mises à jour

L'installation, les mises à jour et la désinstallation reposent sur [Velopack](https://velopack.io).

- **Installateur** `HaayaaApp-win-Setup.exe` : installation pour l'utilisateur courant, sans droits administrateur,
  dans `%LOCALAPPDATA%\HaayaaApp` (`current\` : l'application ; `Update.exe` : le programme de mise à jour ;
  `packages\` : versions téléchargées), raccourcis sur le Bureau et dans le menu Démarrer, runtime WebView2 installé
  s'il manque. L'identifiant du paquet est `HaayaaApp` et non `Haayaa` : le dossier d'installation ne doit jamais être
  celui des données (`%LOCALAPPDATA%\Haayaa`), que la désinstallation supprimerait.
- **Version portable** `HaayaaApp-win-Portable.zip` : même contenu, dans le dossier de votre choix ; elle se met à
  jour sur place.
- **Mises à jour** : deux minutes après le démarrage puis toutes les 12 heures (réglage « Rechercher
  automatiquement », activé par défaut), Haayaa consulte les publications GitHub du dépôt, télécharge la nouvelle
  version en arrière-plan (paquet différentiel quand c'est possible) et l'installe au démarrage suivant, une fois sûr
  d'être la seule instance : une seconde instance n'installe jamais rien. « Redémarrer et installer » (Réglages ›
  À propos) ferme Haayaa normalement (barre des tâches rétablie), installe la version, puis relance Haayaa. Les
  préversions sont ignorées. Le dépôt doit être public : la recherche se fait sans compte GitHub, dans la limite de
  60 requêtes par heure et par adresse IP.
- **Désinstallation** (Paramètres › Applications) : avant de supprimer les fichiers, le désinstallateur lance une
  dernière fois Haayaa.exe, qui ferme normalement l'instance en cours de cette installation (jamais une autre copie,
  compilée depuis les sources par exemple), rétablit la barre des tâches si elle était restée masquée (sauf si une
  autre instance de Haayaa la remplace) et retire le lancement avec Windows s'il désigne cette installation. Les
  données (`%APPDATA%\Haayaa`, `%LOCALAPPDATA%\Haayaa`) sont conservées.
- Une **version compilée depuis les sources** n'utilise pas Velopack (ni recherche de mises à jour, ni journal de
  Velopack) : elle se reconnaît à l'absence d'`Update.exe` dans le dossier parent de l'exécutable.

Le journal de Haayaa indique les recherches (lignes `[mises à jour]`) et la désinstallation (lignes `[installation]`) ;
la bibliothèque Velopack écrit le sien dans `%LOCALAPPDATA%\velopack\velopack_HaayaaApp.log`.

## Compiler, lancer, tester

```powershell
dotnet build Haayaa.sln
dotnet run --project src/App.Host
```

L'icône de Haayaa apparaît dans la zone de notification ; au premier lancement, six widgets sont disposés sur
l'écran principal. L'exécutable compilé est `src/App.Host/bin/Debug/net10.0-windows10.0.19041.0/Haayaa.exe`.

Tests :

```powershell
dotnet test Haayaa.sln
```

```powershell
src\App.Host\bin\Debug\net10.0-windows10.0.19041.0\Haayaa.exe --selftest
```

```powershell
src\App.Host\bin\Debug\net10.0-windows10.0.19041.0\Haayaa.exe --widget-tests
```

- `dotnet test` : tests unitaires de la couche cœur (manifestes, permissions, disposition, stockage, installation…).
- `--selftest` : autotest des permissions dans de vrais WebView2 (un widget sans `system.read` ne peut pas lire le
  processeur, même en contournant l'API ; aucun accès réseau ni fichier sans permission).
- `--widget-tests` : chaque widget intégré est chargé et un scénario y simule l'utilisateur (clics, saisie) puis
  vérifie l'affichage et l'enregistrement (`src/App.Host/Runtime/diagnostics/scenarios`).

Les deux modes de test utilisent un dossier de données temporaire (`%TEMP%\Haayaa-diagnostic`), jamais vos données,
et renvoient le code de sortie 0 en cas de succès. Le rapport détaillé est écrit dans le dossier `logs` de ce dossier.

## Publier une version

Mettez à jour `<Version>` dans `Directory.Build.props` (version des compilations locales), écrivez les nouveautés
dans `docs/versions/<version>.md` (texte de la publication GitHub, facultatif), fusionnez dans `main`, puis envoyez
l'étiquette de la version :

```powershell
git tag v0.2.0
```

```powershell
git push origin v0.2.0
```

Le flux [Publication](../.github/workflows/release.yml) vérifie les tests, récupère la version précédente (pour le
paquet différentiel), construit l'installateur avec `build/package.ps1`, puis crée la publication GitHub avec ses
fichiers (`HaayaaApp-win-Setup.exe`, `HaayaaApp-win-Portable.zip`, paquets `.nupkg`, `releases.win.json`…), plus
le widget d'exemple du guide, prêt à installer (`widget-exemple-compteur.zip`). La version vient de l'étiquette ;
une étiquette avec suffixe (`v0.2.0-beta.1`) crée une préversion. Le flux [CI](../.github/workflows/ci.yml) compile
et teste chaque envoi sur `main` et chaque demande de fusion.

Pour construire l'installateur sur votre machine (l'outil `vpk` est épinglé dans `dotnet-tools.json`) :

```powershell
./build/package.ps1
```

Le résultat est dans `artifacts\Releases` (`-Version x.y.z` pour une autre version, `-Clean` pour reconstruire une
version déjà produite). N'exécutez pas `HaayaaApp-win-Setup.exe` sur une machine de développement si vous voulez
garder votre version compilée : il installe Haayaa et le lance aussitôt. L'installateur n'est pas signé (voir
[MAINTENANCE.md](MAINTENANCE.md)).

## Utilisation

**Écran d'accueil** — Au premier lancement (et une fois après la mise à jour vers 0.1.1), il présente ce que Haayaa
change et contacte, avec un interrupteur pour chaque choix, appliqué aussitôt : dock à la place de la barre des tâches,
touche Windows, démarrage avec Windows, mises à jour automatiques, météo en ligne (accès à Internet du widget Météo).
Réglages › À propos › Revoir l'accueil le rouvre.

**Icône de notification** (clic gauche : réglages ; clic droit : menu) — Mode édition, Ajouter un widget…,
Installer un widget…, Widgets au-dessus des icônes, Dock, Recharger les widgets, Réglages…, Quitter.

**Mode édition** — Win+Maj+E (modifiable), le menu de l'icône ou le clic droit sur le dock. Une barre d'outils
apparaît en haut de l'écran : faites glisser un widget pour le déplacer, sa poignée pour le redimensionner, « × » pour
le supprimer. La grille magnétique aligne les widgets (taille réglable). Échap ou le raccourci quitte le mode édition.

**Réglages**
- Général : démarrer avec Windows, position des widgets (derrière ou au-dessus des icônes), économie de mémoire des
  widgets (activée par défaut), mode développeur (outils de développement F12 dans les widgets, journal détaillé),
  dossier de l'application.
- Apparence : thème (système, sombre, clair), couleur d'accent, couleurs du fond d'écran (palette extraite du
  fond actuel), effet de verre, opacité des cartes, arrondi des coins, ombre des widgets (désactivable).
- Widgets : onglet « Installés » (permissions de chacun, installation depuis un dossier ou une archive .zip, mise à jour,
  désinstallation) et onglet « Disponibles » ([galerie](#galerie-de-widgets)).
- Mode édition : raccourci clavier, grille magnétique.
- Dock : voir ci-dessous.
- Agendas : agendas affichés par le widget Calendrier. « S'abonner » avec le lien iCal d'un agenda (Google Agenda :
  Paramètres de l'agenda › « Adresse secrète au format iCal » ; Outlook : Paramètres › Calendrier › Calendriers
  partagés › Publier un calendrier › lien ICS ; iCloud : agenda partagé en « Calendrier public »), ou « Importer un
  fichier .ics » (copie figée : préférez le lien pour suivre les changements). Couleur (clic sur la pastille),
  affichage, actualisation et retrait de chaque agenda. Les abonnements sont actualisés au démarrage puis toutes
  les heures ; la dernière version reste affichée hors ligne.
- À propos : version, mises à jour (rechercher, redémarrer et installer, recherche automatique), lien vers le code
  source, écran d'accueil, informations système.

## Dock et barre des tâches

Le dock est **activé par défaut et remplace la barre des tâches** dès le lancement de Haayaa (une installation
existante est passée à ce fonctionnement une seule fois, à la mise à jour des réglages ; Réglages › Dock permet de
revenir en arrière).

- **Position** : dock flottant centré en bas de l'écran (avec effet de loupe), ou barre latérale gauche/droite.
- **Contenu** : bouton Démarrer, applications épinglées (reprises de la barre des tâches au premier lancement),
  applications ouvertes (indicateur sous l'icône, plus long et coloré pour l'application active, orange et
  clignotant si une fenêtre demande l'attention), zone d'état, bouton « Afficher le bureau », horloge (clic :
  notifications et calendrier de Windows).
- **Zone d'état** :
  - **Applications en arrière-plan** (Discord, Steam, OneDrive…) : leurs icônes de notification, avec clic gauche,
    double-clic et menu clic droit comme dans la barre des tâches. Les icônes choisies dans Paramètres › Barre des
    tâches › « Autres icônes de la barre d'état système » sont affichées dans le dock, les autres sous la flèche « ^ »,
    en liste (icône et nom, par ordre alphabétique).
  - **Réseau** : type de connexion et accès à Internet, panneau avec carte réseau, adresse, vitesse, signal Wi-Fi et
    raccourcis vers les paramètres.
  - **Son** : volume (molette sur l'icône : ±2 %), panneau avec curseur, coupure du son, choix de la sortie audio,
    mélangeur de volume.
  - **Batterie** (ordinateurs portables) : niveau, charge, temps restant, économiseur d'énergie.
  - Une icône blanche prévue pour une barre sombre est foncée automatiquement en thème clair, pour rester lisible.
- **Clic** sur une application : l'ouvre, active sa dernière fenêtre, la réduit si elle est déjà au premier plan, ou
  passe d'une fenêtre à l'autre. Clic du milieu ou Maj+clic : nouvelle fenêtre. Clic droit : liste des fenêtres,
  épingler/désépingler, fermer.
- **Épingles** : glisser une icône pour la déplacer, la tirer hors du dock pour la retirer ; déposer un raccourci ou un
  exécutable sur le dock pour l'épingler.
- **Espace réservé** : sans masquage automatique, le dock réserve sa place au bord de l'écran (les fenêtres agrandies
  ne le recouvrent pas). Avec le masquage automatique, il se cache et réapparaît quand le pointeur touche le bord.
- **Plein écran** : le dock s'efface devant une application en plein écran (vidéo, jeu, présentation).
- **Fenêtre agrandie** : quand la fenêtre active est agrandie, le dock se cache et lui laisse tout l'écran ; il
  réapparaît quand le pointeur touche le bord (option « Masquer devant les fenêtres agrandies », Réglages › Dock).
- **Clic droit sur le dock** : Gestionnaire des tâches, Paramètres rapides (réseau, son), position, masquage
  automatique, loupe, réglages, désactivation du dock, quitter Haayaa. C'est utile quand la barre des tâches est
  masquée, car la zone de notification (et l'icône de Haayaa) l'est aussi.

**Lanceur d'applications** (bouton Démarrer du dock, **touche Windows** ou Ctrl+Échap) : une fenêtre au centre de
l'écran, sur fond translucide, qui se ferme dès qu'on clique ailleurs (ou Échap, ou de nouveau la touche Windows).

- **Recherche** : tapez dès l'ouverture ; les résultats sont classés (début du nom, début d'un mot, puis le reste,
  accents ignorés) et Entrée ouvre le premier.
- **Accueil** : applications épinglées et **groupes** que vous composez. Glissez une application pour la déplacer
  dans sa section ou vers une autre ; déposez-la sur « Nouveau groupe » pour en créer un. Survolez le titre d'un
  groupe pour le renommer (ou double-clic) ou le supprimer (confirmation, les applications restent installées).
  Au premier lancement, l'accueil reprend les épingles du dock et quelques applications de Windows, plus un groupe
  d'exemple « Utilitaires Windows ».
- **Toutes les applications** : ordre alphabétique avec une lettre par section ; un clic sur une lettre affiche
  l'alphabet pour y sauter directement.
- **Clic droit sur une application** : ouvrir, exécuter en tant qu'administrateur, ouvrir l'emplacement du fichier,
  épingler à l'accueil ou retirer, ajouter à un groupe (ou à un nouveau), retirer du groupe, épingler au dock.
- **Touche Windows** : pressée seule, elle ouvre le lanceur au lieu du menu Démarrer de Windows ; Ctrl+Échap aussi.
  Les raccourcis qui l'utilisent (Win+E, Win+D, Win+L, Win+Maj+S, Win+V…) gardent leur effet. Option « Touche
  Windows » dans Réglages › Dock.
- **Barre du bas** : menu Démarrer de Windows, Explorateur de fichiers, Paramètres, alimentation (verrouiller, se
  déconnecter, veille, redémarrer, arrêter).
- La liste vient du dossier « Applications » de Windows (le même que le menu Démarrer) : applications du Store et
  programmes de bureau, sans les désinstalleurs, liens web ni documents. Désactivez « Lanceur d'applications »
  (Réglages › Dock) pour retrouver le menu Démarrer de Windows sur ce bouton et sur la touche Windows.

**Remplacer la barre des tâches** (activé par défaut) masque la barre des tâches de Windows tant que le dock est actif. Haayaa
enregistre d'abord l'état d'origine (`%LOCALAPPDATA%\Haayaa\taskbar-state.json`) puis active le masquage automatique de
la barre et cache ses fenêtres. La barre est rétablie dans son état d'origine quand vous désactivez l'option ou le
dock, quand vous quittez Haayaa, en cas d'erreur fatale et à la fermeture de session.

Si Haayaa est arrêté brutalement (« Fin de tâche » dans le Gestionnaire des tâches, arrêt forcé), c'est le
**gardien** qui rétablit la barre, aussitôt. Ce petit processus `Haayaa.exe` sans fenêtre (environ 4 Mo de mémoire)
est lancé dès que la barre de Windows est masquée et attend la fin de Haayaa : après un arrêt normal il se termine
sans rien faire, sinon il rend à la barre son état d'origine. Il est lancé par un intermédiaire qui se termine
aussitôt, si bien qu'il n'appartient pas au groupe « Haayaa » du Gestionnaire des tâches : « Fin de tâche » sur
Haayaa ne l'arrête pas. Si le gardien lui-même a été arrêté, la barre est rétablie au démarrage suivant de Haayaa.
En dernier recours :

```powershell
src\App.Host\bin\Debug\net10.0-windows10.0.19041.0\Haayaa.exe --restore-taskbar
```

## Galerie de widgets

L'onglet **Disponibles** de « Ajouter un widget » et de Réglages › Widgets propose des widgets qui ne sont pas livrés avec
Haayaa. « Installer » télécharge le widget, demande votre accord pour ses autorisations, puis le pose sur le bureau.

- **Mises à jour** : Haayaa met à jour tout seul les widgets venus de la galerie, toutes les 12 heures, si les mises à jour
  automatiques sont activées (Réglages › À propos). Une version qui demande une nouvelle autorisation attend votre accord :
  bouton « Mettre à jour » dans Réglages › Widgets. Un widget installé à la main n'est jamais remplacé.
- **Désinstaller** : Réglages › Widgets. Ses données sont supprimées.
- Un widget qui s'appuie sur une nouveauté de Haayaa demande une version minimale, indiquée sur son bouton.
- Pour proposer un widget : [gallery/README.md](../gallery/README.md).

La liste et les archives viennent de la branche `gallery` du dépôt, en HTTPS ; Haayaa vérifie l'empreinte de chaque archive
avant de l'installer.

## Widget Philips Hue

Ce widget se télécharge depuis la [galerie](#galerie-de-widgets). Il réunit deux sources, utilisables l'une sans l'autre :

| Source | Ce qu'elle commande | Ce qu'il faut |
|---|---|---|
| Le **pont Hue** | Allumer, éteindre, régler la luminosité, appliquer une scène, pièce par pièce | Relier le pont une fois |
| L'application **[Hue Sync](https://www.philips-hue.com)** | Synchroniser les lumières avec les jeux, la musique ou la vidéo | Hue Sync installée sur ce PC, ouverte (sa fenêtre peut être réduite) et autorisée |

**Relier le pont** : dans le widget, cliquez sur **Scènes › Relier le pont**, puis appuyez dans la minute sur le gros bouton
du pont. Haayaa le retrouve ensuite seul, même s'il change d'adresse. La roue dentée permet de choisir la pièce affichée,
si votre pont en a plusieurs (chaque widget peut avoir la sienne), et d'oublier le pont.

**Autoriser Haayaa dans Hue Sync** : dans Hue Sync, **Paramètres › Préférences générales**, activez « Commande tierce ».

- **Scènes** : celles que vous avez créées dans l'application Philips Hue, avec leurs couleurs.
- **Jeux, Musique, Vidéo** : démarre la synchronisation dans ce mode, ou en change sans l'arrêter. L'intensité se règle
  pendant la synchronisation ; Hue Sync retient celle de chaque mode.
- **Luminosité** : celle de la pièce ou, pendant la synchronisation, celle de Hue Sync.
- Éteindre ou choisir une scène pendant une synchronisation l'arrête d'abord : tant qu'elle dure, les lumières ignorent les
  autres commandes.
- La flèche en haut à droite affiche Hue Sync, pour les palettes de couleurs et ses autres réglages.

Le widget montre toujours l'état annoncé par le pont et par Hue Sync, y compris les changements faits ailleurs
(interrupteur, téléphone, fenêtre de Hue Sync).

> [!NOTE]
> « Commande tierce » ne demande pas de mot de passe et Hue Sync l'ouvre à tout le réseau local : un autre appareil du
> même réseau pourrait aussi démarrer ou arrêter la synchronisation. Ne l'activez pas sur un réseau que vous partagez
> avec des inconnus. Le pont, lui, n'obéit qu'aux applications autorisées par son bouton.

Philips Hue et Hue Sync sont des marques de leurs propriétaires. Haayaa n'est ni affilié à Signify, ni approuvé par lui.

## Fichiers et données

| Emplacement | Contenu |
|---|---|
| `%APPDATA%\Haayaa\settings.json` | Réglages (thème, raccourci, dock, permissions accordées, pont Hue et sa clé chiffrée…) |
| `%APPDATA%\Haayaa\layout.json` | Disposition des widgets, par écran (identifié par le chemin de périphérique de l'écran) |
| `%APPDATA%\Haayaa\storage\` | Stockage clé/valeur de chaque instance de widget (5 Mo maximum par instance) |
| `%APPDATA%\Haayaa\widgets\` | Widgets tiers installés |
| `%APPDATA%\Haayaa\dock\` | Copies des raccourcis épinglés au dock |
| `%APPDATA%\Haayaa\launcher.json` | Accueil du lanceur : applications épinglées et groupes |
| `%APPDATA%\Haayaa\calendars\` | Agendas importés depuis un fichier .ics (copies) |
| `%LOCALAPPDATA%\Haayaa\logs\` | Journaux (un fichier par jour) |
| `%LOCALAPPDATA%\Haayaa\WebView2\` | Profils WebView2 isolés des widgets |
| `%LOCALAPPDATA%\Haayaa\cache\` | Fichiers temporaires (préparation de l'installation des widgets), dernière version des agendas par abonnement (`calendars\`) |
| `%LOCALAPPDATA%\Haayaa\taskbar-state.json` | État d'origine de la barre des tâches, présent seulement pendant son remplacement par le dock |
| `%LOCALAPPDATA%\HaayaaApp\` | Version installée : application (`current\`), programme de mise à jour, versions téléchargées |

Les fichiers JSON sont écrits de façon atomique (fichier temporaire puis remplacement) ; un fichier illisible est
conservé à part (`.corrupt-<date>`) et remplacé par les valeurs par défaut. L'option `--data-dir <dossier>` déplace toutes ces
données (utile pour tester sans toucher à votre configuration).

## Architecture

```
src/
  App.Host        Application WPF : démarrage, icône de notification, fenêtres hôtes, mode édition, réglages, dock
                  (zone d'état, panneaux réseau/son/batterie), lanceur d'applications, hôtes WebView2 des widgets,
                  pont JavaScript ↔ application, diagnostics
  App.Core        Modèles et logique sans interface : réglages, disposition, accueil du lanceur, manifestes, catalogue,
                  installation, permissions, stockage, palette de couleurs, politique de sécurité du contenu (CSP)
  App.Native      Tout le code Win32 : WorkerW et structure du bureau, fenêtres natives, moniteurs et DPI,
                  barre d'application (AppBar), fenêtres de la barre des tâches, zone de notification, son
                  (Core Audio), applications installées, icônes du shell, captures
  App.SystemInfo  Collecte processeur, mémoire, GPU, disques, réseau, état de la connexion, batterie ;
                  sessions multimédias Windows
widgets/          Widgets intégrés (un dossier par widget), copiés à côté de l'exécutable
gallery/          Widgets à télécharger, publiés séparément (voir gallery/README.md)
docs/             Cette documentation, le guide de création de widget et un exemple
tests/            Tests unitaires (xUnit) de App.Core ; menus de l'icône, dock et galerie essayés avec de vrais clics (GitHub)
```

Dépendances entre couches : `App.Host` → `App.Core`, `App.Native`, `App.SystemInfo` ; `App.Native` et `App.SystemInfo` → `App.Core`.
`App.Core` ne dépend d'aucune autre couche (ni WPF, ni Win32).

### Accrochage au fond d'écran (WorkerW)

1. Haayaa envoie le message `0x052C` à la fenêtre `Progman` : l'Explorateur crée alors une fenêtre `WorkerW` placée
   entre le fond d'écran et les icônes.
2. Deux structures existent, détectées automatiquement et journalisées (`[bureau] Bureau : structure …`) :
   - **ancienne** (Windows 10, Windows 11 jusqu'à 23H2) : la `WorkerW` utile est la sœur suivant la fenêtre qui
     contient `SHELLDLL_DefView` (les icônes) ;
   - **Windows 11 24H2 et plus récents** : la `WorkerW` est une fenêtre enfant de `Progman`, sous `SHELLDLL_DefView`.
3. Chaque écran a sa fenêtre hôte, rattachée par `SetParent` à la `WorkerW` (widgets derrière les icônes) ou à
   `Progman` au-dessus de `SHELLDLL_DefView` (widgets au-dessus des icônes). Une région découpe la fenêtre hôte selon
   les widgets : le reste du bureau reste cliquable.
4. Win+D réduit les fenêtres mais ne touche pas au bureau : les widgets restent visibles. Si l'Explorateur redémarre
   (message `TaskbarCreated`, ou contrôle périodique de la validité des fenêtres), Haayaa se réattache seul.

### Zone de notification du dock

Les applications publient leurs icônes avec `Shell_NotifyIcon`, qui envoie un message `WM_COPYDATA` à la première
fenêtre de classe `Shell_TrayWnd`. Quand le dock remplace la barre des tâches, Haayaa crée sa propre fenêtre
`Shell_TrayWnd`, invisible et placée avant celle de l'Explorateur : il lit chaque icône (ajout, modification,
suppression, version, info-bulle) **puis transmet le message à l'Explorateur**, qui continue de tout recevoir. Au
démarrage et à l'arrêt, le message `TaskbarCreated` invite les applications à republier leurs icônes. Les clics sur
une icône du dock sont renvoyés à l'application avec le message de rappel qu'elle a choisi (format de la version 4
ou des versions antérieures). Les icônes système de l'Explorateur (son, réseau, batterie) sont remplacées par les
indicateurs du dock ; le choix « affichée / cachée » vient des réglages de Windows
(`HKCU\Control Panel\NotifyIconSettings`).

### Touche Windows

Un crochet clavier bas niveau (`WH_KEYBOARD_LL`), sur un fil dédié, observe la touche Windows. Son appui est transmis
tel quel : les raccourcis Win+lettre (Win+E, Win+L, Win+Maj+S…) fonctionnent normalement. Si aucune autre touche n'a
été pressée avant le relâchement, Haayaa retient ce relâchement, envoie une touche neutre (code `0xE8`, non attribué)
puis rejoue le relâchement : Windows voit « Windows, touche neutre, relâchement », ne considère plus la touche comme
« seule » et n'ouvre pas son menu Démarrer ; le lanceur s'ouvre à la place. La touche neutre doit être envoyée au
relâchement et non à l'appui : envoyée depuis le crochet pendant l'appui, Windows la traite avant la touche Windows
encore en attente, qui redevient « seule », et les deux menus s'ouvraient. Ctrl+Échap est retenu et remplacé par
l'ouverture du lanceur. Par sécurité, le crochet laisse tout passer si l'interface de Haayaa ne répond plus depuis
quelques secondes (la touche Windows retrouve alors le menu Démarrer), et il disparaît avec le processus : rien n'est
à rétablir après un arrêt brutal.

### Widgets

- Un widget = un dossier `manifest.json` + `index.html` (+ CSS, JS, images), servi depuis l'origine virtuelle
  `https://widget.haayaa.example/`. Le SDK commun (`widget.css`, `widget.js`) est servi par
  `https://app.haayaa.example/sdk/`.
- Chaque instance a son propre contrôle WebView2 et son propre profil de données (cookies, stockage web,
  cache) : deux widgets ne partagent rien.
- L'API `window.app` est injectée avant le chargement de la page. Chaque appel passe par
  `chrome.webview.postMessage` puis par le routeur de l'application, qui **vérifie la permission côté hôte** avant
  d'exécuter quoi que ce soit.

## Sécurité et confidentialité

- **Pas de réseau par défaut** : un widget sans permission `network` tourne dans un environnement WebView2 dont tout
  le trafic part vers un proxy inexistant (WebRTC compris), en plus d'une politique de sécurité du contenu qui
  n'autorise que ses propres fichiers. Avec la permission, seules les adresses HTTPS/WSS sont autorisées, et
  uniquement les hôtes listés dans `networkHosts` si le manifeste en déclare.
- **Pas d'accès aux fichiers** : seuls les fichiers du dossier du widget sont servis ; les chemins sortant du dossier
  sont refusés ; les URL `file:` et la navigation hors de l'origine du widget sont bloquées.
- **Permissions vérifiées par l'hôte** pour chaque appel (`permission_denied` sinon). Les vérifications côté
  JavaScript ne sont qu'indicatives.
- **Galerie** : contactée seulement quand vous ouvrez l'onglet « Disponibles », et pour mettre à jour un widget qui en vient.
  L'empreinte SHA-256 de chaque archive est vérifiée ; un widget de la galerie est isolé et soumis aux autorisations comme
  les autres.
- **Installation contrôlée** : manifeste validé, archive limitée (64 Mo, 4 000 fichiers), chemins d'archive
  vérifiés (pas d'écriture hors du dossier cible), permissions confirmées par l'utilisateur.
- Les widgets intégrés reçoivent leurs permissions par défaut (ils font partie de l'application) ; vous pouvez les
  retirer dans Réglages › Widgets.
- La météo n'envoie que les coordonnées de la ville choisie à Open-Meteo (et le texte d'une recherche de ville) ;
  l'interrupteur « Météo en ligne » de l'écran d'accueil lui retire l'accès à Internet.
- Les agendas par abonnement sont téléchargés par Haayaa depuis le lien que vous avez collé (et uniquement lui) ; ce
  lien, souvent secret, reste dans `settings.json` : les widgets ne voient que les événements, et le journal ne garde
  que le nom du serveur.
- Le widget Philips Hue n'a d'échanges qu'avec votre pont, en HTTPS sur le réseau local, et avec Hue Sync, sur l'ordinateur
  lui-même (`127.0.0.1`), et seulement tant qu'il est sur le bureau. Haayaa vérifie que le certificat du pont est signé par
  Philips Hue avant de lui présenter sa clé. Cette clé est chiffrée par Windows pour votre compte (DPAPI) ; aucun widget ne
  la voit, pas plus que l'adresse du pont. Internet ne sert qu'au moment de relier le pont, si la recherche sur le réseau
  local ne donne rien : Haayaa demande alors son adresse au service de Philips Hue (`discovery.meethue.com`).
- La recherche de mises à jour (version installée uniquement, désactivable) interroge l'API de GitHub
  (`api.github.com`) puis télécharge les fichiers de la publication (`github.com`) : sans compte ni identifiant, GitHub
  ne voit que l'adresse IP, comme pour toute page web.
- Aucune autre donnée ne quitte l'ordinateur : pas de télémétrie. Le détail est dans la
  [Code signing policy](../CODE_SIGNING_POLICY.md).

## Consommation de ressources

Mesures du 20/12/2026 sur une copie de test (5 widgets, dock et lanceur actifs, 32 cœurs logiques) :

- **Processeur** : environ 0,05 % au repos.
- **Mémoire vive** (Gestionnaire des tâches) : environ 210 Mo avec l'économie de mémoire des widgets, 340 Mo sans.
  Haayaa.exe en occupe environ 80 Mo, l'affichage des widgets 75 Mo et les moteurs WebView2 50 Mo. La mémoire validée
  (environ 680 Mo) ne change pas : l'économie rend surtout de la mémoire vive au système. En utilisation normale
  (version installée, 2 h 30 de mesures le 21/12/2026) : 281 Mo en moyenne, de 198 à 370 Mo.
- **Moteurs WebView2** : il y en a deux quand des widgets avec et sans accès réseau sont affichés (isolation
  réseau). Le processus d'un moteur se termine quand plus aucun widget ne l'utilise.
- **Ramasse-miettes .NET** : un budget de 4 Mo pour la génération 0 fait gagner environ 20 Mo à Haayaa.exe, mais il ne
  se règle que par la variable d'environnement `DOTNET_GCgen0size=400000`, pas par `runtimeconfig.json`.

## Options de ligne de commande

| Option | Effet |
|---|---|
| `--edit` | Démarre en mode édition |
| `--settings` | Ouvre les réglages au démarrage |
| `--data-dir <dossier>` | Utilise un autre dossier de données (instance isolée) |
| `--gallery <dossier>` | Lit la galerie de widgets dans un dossier préparé par `build/gallery.ps1` (ou à une autre adresse HTTPS), pour l'essayer avant de la publier |
| `--restore-taskbar` | Rétablit la barre des tâches de Windows (instance en cours comprise) puis quitte |
| `--selftest` | Autotest des permissions (code de sortie 0 si conforme) |
| `--widget-tests` | Tests fonctionnels des widgets intégrés (code de sortie 0 si tout passe) |
| `--render-ui <dossier>` | Enregistre une image de chaque fenêtre de l'interface (thèmes clair et sombre) puis quitte |
| `--dump-desktop` | Journalise l'arbre des fenêtres du bureau (diagnostic WorkerW) puis quitte |
| `--test-clock` | Affiche une horloge de test sur chaque écran (vérification de la phase 1) |
| `--capture-desktop <png>` | Capture le bureau (fenêtre `Progman`) après `--capture-delay <s>` secondes (6 par défaut) |
| `--capture-screen` | Avec `--capture-desktop` : capture aussi l'écran réel, un fichier par écran |
| `--capture-widgets <dossier>` | Avec `--widget-tests` : enregistre le rendu de chaque widget testé (son contenu seul, données d'essai) |
| `--capture-dock <png>` | Enregistre une image du dock après le délai de capture, et une image de chacun de ses panneaux (`<png>-tray.png`, `-network`, `-sound`, `-battery`) |
| `--open-launcher <s>` | Ouvre le lanceur après `s` secondes (comme le bouton Démarrer), journalise son état puis le referme |
| `--simulate-reattach <s>` | Simule un redémarrage de l'Explorateur après `s` secondes |
| `--exit-after <s>` | Quitte automatiquement après `s` secondes |
| `--taskbar-guard-launch`, `--taskbar-guard` | Usage interne : processus gardien de la barre des tâches, lancé par Haayaa lui-même |
| `--veloapp-…` | Usage interne : étapes de l'installateur et du désinstallateur (Velopack) |

## Dépannage

- **Aucun widget visible** : consultez le journal (`%LOCALAPPDATA%\Haayaa\logs`), lignes `[bureau]` (structure
  détectée, accrochage). `Haayaa.exe --dump-desktop` décrit l'arbre des fenêtres du bureau. Un fond d'écran en
  diaporama ou un logiciel de fonds animés peut recréer la `WorkerW` : Haayaa se réattache, mais signalez le cas.
- **« WebView2 introuvable »** : installez le runtime WebView2 (lien ci-dessus).
- **« Windows a protégé votre ordinateur »** au lancement de l'installateur : Haayaa n'est pas signé numériquement ;
  cliquez sur Informations complémentaires, puis Exécuter quand même.
- **« Impossible de vérifier les mises à jour »** : pas de connexion, dépôt privé ou limite de requêtes de GitHub
  atteinte (60 par heure et par adresse IP). Nouvel essai 12 heures plus tard, ou avec le bouton Rechercher ; le
  journal en donne la raison (lignes `[mises à jour]`).
- **Le raccourci Win+Maj+E ne marche pas** : il est peut-être utilisé par une autre application ; changez-le dans
  Réglages › Mode édition (une notification signale l'échec au démarrage).
- **Barre des tâches restée en masquage automatique** (Haayaa et son gardien arrêtés brutalement pendant le
  remplacement : l'Explorateur réaffiche aussitôt sa barre, mais elle reste en masquage automatique) : relancez
  Haayaa, qui rétablit l'état d'origine dès le démarrage, ou utilisez `Haayaa.exe --restore-taskbar`. Le journal
  indique les interventions du gardien (lignes `[gardien]`). Sans Haayaa :
  Paramètres › Personnalisation › Barre des tâches › Comportements de la barre des tâches › décocher
  « Masquer automatiquement la barre des tâches ».
- **« Impossible de joindre la galerie »** : pas de connexion, ou GitHub (`raw.githubusercontent.com`) bloqué par le réseau.
  Le journal en donne la raison (lignes `[galerie]`).
- **Un widget est bloqué** : menu › Recharger les widgets. Les erreurs JavaScript des widgets sont écrites dans le
  journal (`[widget:<id>]`).
- **Le widget Philips Hue ne trouve pas le pont** : il doit être allumé et sur le même réseau que l'ordinateur (pas sur un
  réseau invité ni derrière un VPN). « Pont à relier de nouveau » : la clé de Haayaa a été effacée du pont, ou le pont
  remplacé ; reliez-le comme la première fois.
- **Le widget Philips Hue demande d'autoriser Haayaa dans Hue Sync** : Hue Sync est ouvert mais n'accepte pas encore de
  commandes ; activez « Commande tierce » (voir [Widget Philips Hue](#widget-philips-hue)). Le widget se connecte ensuite
  seul, en quelques secondes. Le journal note chaque changement (lignes `[hue]`).
- **Une application en arrière-plan n'apparaît pas dans le dock** : elle n'a pas republié son icône (certaines
  applications ne réagissent pas au message `TaskbarCreated`) ; la redémarrer suffit. Le journal liste les icônes
  reçues (`[dock] zone d'état : …`).
- **Une icône de notification est sous la flèche au lieu d'être dans le dock** (ou l'inverse) : choix fait dans
  Paramètres › Personnalisation › Barre des tâches › Autres icônes de la barre d'état système (lien « Choisir les
  icônes affichées » sous la flèche), relu toutes les 10 secondes.
- **Le lanceur ne montre pas une application** : seules les applications du dossier « Applications » de Windows (menu
  Démarrer) sont listées ; la liste est relue à chaque ouverture si elle date de plus d'une minute.

## Limites connues

- Le dock s'affiche sur l'écran principal uniquement.
- Agendas : lecture seule, par lien iCal ou fichier .ics (pas de connexion à un compte Google ou Microsoft). Google
  Agenda et Outlook ne mettent à jour leur lien iCal que de temps en temps (parfois plusieurs heures) : un événement
  tout juste créé peut tarder à apparaître.
- Haayaa n'est pas signé numériquement : SmartScreen avertit au lancement de l'installateur tant qu'il n'a pas
  acquis de réputation (voir [MAINTENANCE.md](MAINTENANCE.md)).
- Quand la fenêtre active appartient à une application lancée en administrateur, la touche Windows ouvre le menu
  Démarrer de Windows : Windows ne transmet pas ses touches à un programme non élevé. De même, un jeu qui désactive la
  touche Windows la désactive aussi pour le lanceur.
- Le nom du réseau Wi-Fi n'est pas affiché : Windows 11 24H2 le réserve aux applications autorisées à utiliser la
  localisation (le type de connexion, le signal et l'accès à Internet le sont).
- Widget Philips Hue : les palettes de couleurs de Hue Sync et sa zone de divertissement se choisissent dans Hue Sync, qui
  ne les ouvre pas aux autres applications. Un seul pont à la fois ; les premiers ponts ronds ne sont pas pris en charge.
- Le lecteur multimédia dépend des applications qui publient leur lecture auprès de Windows (Spotify, navigateurs,
  lecteurs récents…).
- L'utilisation de la carte graphique dépend des compteurs de performances « GPU Engine » de Windows.
- Développé et vérifié sous Windows 11 (build 26300) sur un écran 4K à 150 % ; le multi-écran à échelles mixtes et
  Windows 10 suivent les mêmes chemins de code mais n'ont pas pu être essayés sur cette machine.
