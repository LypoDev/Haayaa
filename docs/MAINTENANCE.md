# Maintenance

Ce qu'il faut surveiller pour que Haayaa reste fiable, et les chantiers identifiés. Haayaa s'appuie sur des
comportements de Windows que Microsoft ne documente pas ou ne garantit pas : une mise à jour de Windows peut les
changer sans préavis.

- [Après chaque mise à jour majeure de Windows](#après-chaque-mise-à-jour-majeure-de-windows)
- [Galerie de widgets](#galerie-de-widgets)
- [Philips Hue](#philips-hue)
- [Tests](#tests)
- [Fichiers à découper](#fichiers-à-découper)
- [Versions et dépendances](#versions-et-dépendances)
- [Signature de code](#signature-de-code)

## Après chaque mise à jour majeure de Windows

Mises à jour de fonctionnalités (24H2, 25H2…) et versions Insider : vérifier chaque mécanisme ci-dessous, de
préférence sur une machine de test, avant de publier une version qui en dépend.

| Mécanisme (non documenté ou fragile) | Code | À vérifier |
|---|---|---|
| Fenêtre `WorkerW` derrière les icônes du bureau, créée par le message `0x052C` envoyé à `Progman` ; sa place dans l'arbre des fenêtres a changé avec Windows 11 24H2 | `App.Native/Desktop/`, `App.Host/Desktop/` | Widgets visibles derrière les icônes au démarrage, après Win+D et après un redémarrage de l'Explorateur ; `Haayaa.exe --dump-desktop` |
| Masquage de la barre des tâches (`Shell_TrayWnd`, `Shell_SecondaryTrayWnd`) et de son masquage automatique (`SHAppBarMessage`) | `App.Host/Dock/TaskbarReplacement.cs`, `App.Native/Shell/WindowsTaskbar.cs` | Barre de Windows invisible, fenêtres agrandies jusqu'au dock, barre rétablie à la fermeture, avec `--restore-taskbar` et après « Fin de tâche » (gardien) |
| Relais de la zone de notification : Haayaa reçoit les messages `Shell_NotifyIcon` (`WM_COPYDATA`) puis les transmet à l'Explorateur | `App.Native/Shell/NotificationAreaHost.cs` | Toutes les icônes d'arrière-plan dans le dock (OneDrive, Discord, Steam…), clic gauche, clic droit, notifications |
| Préférences d'affichage des icônes (`HKCU\Control Panel\NotifyIconSettings`, valeur `IsPromoted`) | `App.Native/Shell/KnownFolders.cs`, `App.Host/Dock/DockStatusArea.cs` | Une icône déplacée sous la flèche dans les Paramètres de Windows change de place dans le dock en moins de 10 s |
| Touche Windows : crochet clavier bas niveau, touche de masquage `vkE8` rejouée au relâchement | `App.Native/Input/StartKeyHook.cs`, `App.Core/Input/StartKeyTracker.cs` | Win seule : seul le lanceur s'ouvre ; Win+E, Win+L, Win+D, Win+Maj+S fonctionnent toujours ; Ctrl+Échap |
| Nom du réseau Wi-Fi (réservé aux applications autorisées à utiliser la localisation depuis 24H2), compteurs « GPU Engine » | `App.SystemInfo/` | Panneau Réseau du dock, moniteur système |

Les journaux aident à situer une régression : lignes `[bureau]`, `[dock]`, `[gardien]`.

## Galerie de widgets

Mode d'emploi pour ajouter, modifier ou retirer un widget : [gallery/README.md](../gallery/README.md). Code :
`App.Core/Widgets/WidgetGallery.cs` (liste, téléchargement, vérification) et `App.Host/Services/GalleryService.cs`
(installation, mises à jour).

- Haayaa lit `index.json` et les archives sur la branche `gallery`, écrite seulement par le flux `gallery.yml`. Ne pas la
  supprimer ni la renommer : toutes les versions installées depuis la 0.1.4 s'en servent.
- Une archive publiée n'est jamais modifiée. GitHub peut servir une liste vieille de quelques minutes : elle désigne alors
  une ancienne archive, toujours présente.
- Les widgets installés depuis la galerie suivent la dernière version publiée, même dans un Haayaa plus ancien. Un
  changement de l'API `window.app` doit donc rester compatible, ou le widget relever son `minAppVersion` : les anciennes
  versions de Haayaa gardent alors la version du widget qu'elles ont.
- Changer la forme de `index.json` : augmenter `format`, que les anciennes versions refusent avec un message clair.

## Philips Hue

Code : `App.Core/Hue/` ; côté Windows, `HueSyncApp`, `HueBridgeFinder` et `HueAccountStore` dans `App.Host/Services/`.

**Pont Hue** : API locale officielle, version 2 ([documentation](https://developers.meethue.com/develop/hue-api-v2/), compte
gratuit nécessaire ; description ouverte : [OpenHue](https://github.com/openhue/openhue-api)).

- Le pont se trouve par mDNS (`_hue._tcp`), et remet une clé après un appui sur son bouton.
- Son certificat porte son identifiant et il est signé par une autorité de Philips Hue. `hue-roots.pem` en contient deux,
  identiques dans plusieurs projets libres : `root-bridge` (jusqu'en 2038) et `Hue Root CA 01` (depuis 2025, jusqu'en 2051).
  Si Signify en ajoute une troisième, les ponts concernés resteront utilisables : Haayaa retient l'empreinte d'un certificat
  inconnu au moment où l'on presse le bouton.
- État tenu à jour par le flux d'événements, jamais par des lectures répétées ; une commande groupée par seconde au plus.

**Hue Sync** : option « Commande tierce », ajoutée avec la version 1.12 pour le Stream Deck. Signify ne documente pas ses
messages : ils ont été relevés dans Hue Sync 1.13.1 et recoupés avec la description du projet
[HueGhost](https://github.com/engabd11/HueGhost/blob/main/docs/hue-sync-public-control.md) (licence MIT). Une mise à jour
de Hue Sync peut les changer.

- WebSocket sur le port 24851, sans mot de passe ; messages JSON en texte.
- Hue Sync envoie, à la connexion puis après chaque changement :
  `{"event":"app_state_update", "data":{"state":"syncing", "mode":"music", "intensity":"high", "bri":56}}`
  (`state` : `bridge_disconnected`, `bridge_connected` ou `syncing`).
- Il accepte cinq commandes, et aucune autre : `start_sync` (`mode` et `intensity` facultatifs), `stop_sync`,
  `set_app_mode` (`mode`), `set_intensity` (`intensity`), `inc_bri` (`step`, un écart positif ou négatif). Il ignore sans
  répondre une commande inconnue, et un changement de mode ou d'intensité quand la synchronisation est arrêtée.

**Tests** : `HueTestHome` réunit un faux pont et un faux Hue Sync ; aucun test n'agit sur de vraies lumières. En
contrepartie, ils ne voient pas un changement fait par Signify. Après une mise à jour de Hue Sync, ou avant de publier une
version qui touche à ce code, essayer le widget pour de vrai : chaque mode, intensité, luminosité, scène et extinction pendant
la synchronisation, fermeture puis réouverture de Hue Sync, pont débranché puis rebranché.

## Tests

**Automatiques**

- `dotnet test` : 412 tests unitaires de la couche cœur (manifestes, permissions, disposition, réglages, agendas,
  galerie de widgets, lumières Philips Hue, touche Windows, gardien…), lancés par la CI à chaque envoi sur `main` et pour
  chaque demande de fusion.
- `tests/App.TrayMenu.Check` : menu de l'icône de notification, menus et panneaux du dock, avec de vrais clics (délai
  d'ouverture, clic ailleurs, Échap, choix au clavier et à la souris, retour à l'application active), et installation d'un
  widget depuis l'onglet « Disponibles ». Il prend la souris et le premier plan : il ne se lance que sur les machines de
  GitHub, quand une demande de fusion touche à l'icône, au dock ou à la galerie, ou depuis l'onglet Actions (« Menus de
  l'icône et du dock »).
- `Haayaa.exe --selftest` : isolation des widgets dans de vrais WebView2 (réseau, fichiers, permissions).
- `Haayaa.exe --widget-tests` : scénarios d'utilisation de chaque widget intégré (et de ceux de la galerie, dans une version
  de développement), puis mise à jour d'un widget de la galerie pendant qu'il est affiché.
- `Haayaa.exe --render-ui <dossier>` : une image de chaque fenêtre, en thème clair et sombre, à comparer d'une
  version à l'autre.

Les modes de `Haayaa.exe` utilisent un dossier de données temporaire (jamais vos données) et ne remplacent pas la barre
des tâches ; `--render-ui` n'accroche rien au bureau.

**Manuels, avant chaque publication** : ce qui dépend d'une vraie saisie ou du vrai bureau n'est pas automatisé.

- Touche Windows et Ctrl+Échap (voir le tableau ci-dessus).
- Clic droit sur les icônes de notification affichées dans le dock ; contenu des panneaux Réseau, Son et Batterie.
- Glisser-déposer dans le lanceur (groupes, épingles) et dans le dock.
- Une fenêtre agrandie ou en plein écran masque le dock, qui revient ensuite.
- Redémarrage de l'Explorateur, veille puis reprise, ajout d'un écran ou changement d'échelle.
- « Fin de tâche » sur Haayaa dans le Gestionnaire des tâches : la barre de Windows revient aussitôt (gardien).
- Installation avec `HaayaaApp-win-Setup.exe`, mise à jour et désinstallation, sur une machine de test.

D'autres essais avec de vrais clics sont possibles sur le modèle de `tests/App.TrayMenu.Check` (lanceur, glisser-déposer) :
ils prennent le clavier et la souris, donc toujours sur une machine dédiée, jamais sur un poste utilisé.

**Endurance** : `tools/endurance.ps1` relève en lecture seule la mémoire, les handles et les objets GDI/USER de
Haayaa et de ses moteurs WebView2 pendant plusieurs heures, puis résume leur évolution par heure. Une fuite se voit à
une hausse régulière ; la mémoire varie normalement avec l'utilisation (lanceur, panneaux, widgets).

```powershell
./tools/endurance.ps1 -Hours 3 -Out endurance.csv
```

Mesures du 20/12/2026 (version .NET 8, utilisation normale, un relevé toutes les 3 minutes pendant une heure) :
Haayaa.exe entre 71 et 126 Mo de mémoire vive privée (178 à 236 Mo de mémoire validée), 1 252 à 1 421 handles, 28 à
43 threads, 74 à 83 objets GDI et 73 à 95 objets USER, sans hausse continue : les variations suivent l'utilisation
(ouverture du lanceur et des panneaux). Mesures de référence au repos : [Consommation de
ressources](README.md#consommation-de-ressources).

Vérification avec la version .NET 10 (même jour, 37 minutes, un relevé toutes les 3 minutes) : Haayaa.exe entre 81
et 129 Mo de mémoire vive privée (178 à 218 Mo de mémoire validée), 1 277 à 1 399 handles, 29 à 34 threads, 77 à
78 objets GDI et 90 à 93 objets USER ; avec ses moteurs WebView2, 682 à 757 Mo de mémoire validée. Mêmes ordres de
grandeur qu'avec .NET 8, sans hausse continue.

Version 0.1.1 installée (21/12/2026, 2 h 30 d'utilisation normale, un relevé toutes les 3 minutes, interrompue par
l'arrêt du PC) : Haayaa.exe entre 48 et 122 Mo de mémoire vive privée (167 à 244 Mo de mémoire validée), 1 329 à
1 492 handles, 32 à 40 threads, 81 à 92 objets GDI et 90 à 98 objets USER ; avec ses moteurs WebView2, 281 Mo de
mémoire vive en moyenne (198 à 370 Mo) et 654 à 780 Mo de mémoire validée. La mémoire baisse puis remonte avec
l'utilisation. La dernière heure est en légère hausse, ce que cette durée ne suffit pas à expliquer. Reste à faire : une
mesure d'une journée entière.

## Fichiers à découper

Trois fichiers dépassent 900 lignes. Ils mélangent plusieurs responsabilités et sont les plus risqués à modifier :

| Fichier | Lignes | Découpage proposé |
|---|---|---|
| `src/App.Host/Dock/DockStatusArea.cs` | 1 410 | Icônes de notification, panneau Réseau, panneau Son, panneau Batterie, menu de l'icône de Haayaa |
| `src/App.Host/Launcher/LauncherWindow.xaml.cs` | 1 146 | Accueil (groupes, épingles, glisser-déposer), liste alphabétique, recherche, tuiles |
| `src/App.Host/Dock/DockController.cs` | 952 | Remplacement de la barre des tâches et masquage devant les fenêtres agrandies, applications épinglées et fenêtres ouvertes, messages de Windows |

À surveiller ensuite : `AppHost.cs` (850 lignes), `DockWindow.xaml.cs` (800), `NotificationAreaHost.cs` (740).

Méthode : d'abord des classes partielles par domaine (aucun changement de comportement, relecture facile), puis
extraire la logique pure dans des classes testées, comme `StartKeyTracker` (touche Windows) ou `TaskbarGuardCommand`
(gardien).

## Versions et dépendances

| Élément | Version | Suivi |
|---|---|---|
| .NET | 10 (LTS) | Pris en charge jusqu'en novembre 2028 : passer à .NET 12 (LTS, prévu fin 2027) avant. `global.json` accepte tout SDK 10.0 |
| Microsoft.Web.WebView2 | 1.0.4402.50 | Suivre les versions stables du SDK ; le runtime WebView2 se met à jour avec Windows |
| Velopack | 1.2.161 | Même version pour le paquet NuGet (`App.Host.csproj`) et l'outil `vpk` (`dotnet-tools.json`) |
| Actions GitHub | `actions/checkout@v7`, `actions/setup-dotnet@v6` | Mettre à jour quand GitHub annonce la fin de prise en charge de leur version de Node.js |

## Signature de code

L'installateur et les exécutables ne sont pas signés : SmartScreen avertit au premier lancement tant que le fichier
n'a pas acquis de réputation, et certains antivirus s'en méfient davantage. La politique publique du projet est dans
[CODE_SIGNING_POLICY.md](../CODE_SIGNING_POLICY.md) : à tenir à jour (rôles, connexions réseau) à chaque changement.

**Voie choisie : [SignPath Foundation](https://signpath.org)**, signature gratuite des projets open source
([conditions](https://signpath.org/terms), relues en décembre 2026) :

- licence reconnue par l'OSI pour tout le code (MIT), aucun composant propriétaire, projet maintenu et déjà publié
  sous la forme à signer, fonctionnalités décrites sur la page de téléchargement ;
- binaires construits de façon vérifiable par une CI depuis le dépôt, chaque signature approuvée à la main ;
- authentification multifacteur pour tous les membres, sur SignPath et sur GitHub ;
- « Code signing policy » nommée sur la page d'accueil et sur les pages de téléchargement, avec la mention
  « Free code signing provided by SignPath.io, certificate by SignPath Foundation », les rôles et une déclaration de
  confidentialité ;
- un logiciel qui envoie des données à des systèmes que l'utilisateur n'a pas choisis doit le dire dans sa politique
  de confidentialité, l'afficher à l'installation et permettre de le désactiver : c'est le rôle de l'écran d'accueil
  (mises à jour, météo en ligne) ;
- désinstallation fournie, aucun changement du système sans avertissement, pas d'outil de piratage ;
- réputation vérifiable du projet exigée, acceptation discrétionnaire.

Une fois accepté : ajouter la mention dans CODE_SIGNING_POLICY.md (au présent) et dans les notes de version, puis la
signature dans `build/package.ps1` (paramètres de signature de `vpk pack`) et dans le flux de publication, selon la
procédure fournie par SignPath. Les métadonnées des fichiers signés (nom du produit, version) doivent rester
constantes d'une construction à l'autre.

Autres pistes, si SignPath refuse :

- Azure Artifact Signing (ex-Trusted Signing, Microsoft) : abonnement mensuel, réservé aux particuliers des
  États-Unis et du Canada au moment de la recherche ; pris en charge par `vpk pack` (`--azureTrustedSignFile`).
- Certificat Certum « Open Source Code Signing » : environ 25 € par an sur carte à puce, ou 49 € en version cloud
  (prix de décembre 2026, à vérifier), utilisable avec `vpk pack --signParams`. Un certificat ordinaire (non EV)
  n'efface pas SmartScreen d'emblée : la réputation s'acquiert avec les téléchargements.
