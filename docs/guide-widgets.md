# Créer un widget pour Haayaa

Un widget Haayaa est une petite page web : un dossier avec un `manifest.json`, une page `index.html` et, si besoin,
des fichiers CSS, JavaScript et des images. Haayaa l'affiche sur le fond d'écran, dans son propre contrôle WebView2
(moteur Chromium d'Edge), et lui donne accès à une API JavaScript, `window.app`, filtrée selon les permissions que
l'utilisateur a accordées.

- [Démarrage rapide](#démarrage-rapide)
- [Structure d'un widget](#structure-dun-widget)
- [Le manifeste](#le-manifeste)
- [Permissions](#permissions)
- [L'API `window.app`](#lapi-windowapp)
- [Style et thème](#style-et-thème)
- [Utilitaires `W`](#utilitaires-w)
- [Taille, redimensionnement et mode édition](#taille-redimensionnement-et-mode-édition)
- [Réseau](#réseau)
- [Empaqueter et installer](#empaqueter-et-installer)
- [Déboguer](#déboguer)
- [Bonnes pratiques](#bonnes-pratiques)

## Démarrage rapide

Le dossier [`examples/compteur`](examples/compteur) contient un widget complet : un compteur enregistré entre deux
sessions et l'utilisation du processeur.

1. Téléchargez
   [widget-exemple-compteur.zip](https://github.com/LypoDev/Haayaa/releases/latest/download/widget-exemple-compteur.zip),
   publié avec chaque version (ou prenez le dossier `docs/examples/compteur` d'une copie du dépôt).
2. Ouvrez Réglages › Widgets › **Installer un widget…** (ou menu de l'icône de notification › Installer un widget…)
   et choisissez l'archive (ou le `manifest.json` du dossier).
3. Acceptez ou refusez les permissions demandées (`storage`, `system.read`).
4. Ajoutez le widget depuis le panneau « Ajouter un widget » (mode édition), ou avec « Ajouter au bureau » dans
   Réglages › Widgets.

Pour développer, modifiez ensuite les fichiers du widget installé, dans `%APPDATA%\Haayaa\widgets\exemple.compteur\`,
puis menu › **Recharger les widgets** : les fichiers sont relus (pas de cache). Activez le mode développeur
(Réglages › Général) pour ouvrir les outils de développement avec F12 dans le widget.

## Structure d'un widget

```
compteur/
  manifest.json     description du widget (obligatoire)
  index.html        page d'entrée (nom modifiable avec « entry »)
  compteur.css      vos styles
  compteur.js       votre script
  images/…          vos ressources
```

La page est servie depuis l'origine `https://widget.haayaa.example/` : utilisez des chemins relatifs
(`compteur.js`, `images/logo.svg`). Seuls les fichiers du dossier sont accessibles.

Une page minimale :

```html
<!DOCTYPE html>
<html lang="fr">
<head>
<meta charset="utf-8">
<title>Compteur</title>
<link rel="stylesheet" href="https://app.haayaa.example/sdk/widget.css">
<link rel="stylesheet" href="compteur.css">
</head>
<body>
<div class="card">
  <div class="header"><span class="title">Compteur</span></div>
  <div class="value" id="value">0</div>
  <button class="btn primary" id="plus">+1</button>
</div>
<script src="https://app.haayaa.example/sdk/widget.js"></script>
<script src="compteur.js"></script>
</body>
</html>
```

```js
W.ready(async (app) => {
  let count = await W.storage.get('count', 0);
  const show = () => { W.$('#value').textContent = count; };
  W.$('#plus').addEventListener('click', () => { count++; show(); W.storage.set('count', count); });
  show();
});
```

`widget.css` et `widget.js` (le SDK) sont facultatifs mais donnent l'apparence commune des widgets intégrés
(verre dépoli, thème clair/sombre, couleurs du fond d'écran) et des utilitaires pratiques. `window.app` est toujours
disponible, avec ou sans SDK : il est injecté avant le chargement de la page.

## Le manifeste

```json
{
  "id": "exemple.compteur",
  "name": "Compteur",
  "version": "1.0.0",
  "author": "Exemple du guide",
  "description": "Un compteur enregistré entre deux sessions.",
  "category": "Exemples",
  "defaultSize": { "width": 260, "height": 210 },
  "minSize": { "width": 180, "height": 150 },
  "maxSize": { "width": 600, "height": 420 },
  "resizable": true,
  "permissions": ["storage", "system.read"]
}
```

| Champ | Obligatoire | Description |
|---|---|---|
| `id` | oui | Identifiant unique : 3 à 64 caractères parmi `a-z`, `0-9`, `.`, `_`, `-`, commençant et finissant par une lettre ou un chiffre. Conseil : `auteur.nom` (le préfixe `haayaa.` est celui des widgets de Haayaa ; un widget tiers ne peut pas reprendre l'identifiant d'un widget intégré). |
| `name` | oui | Nom affiché (64 caractères au plus). |
| `version` | oui | `1.0`, `1.0.0` ou `1.0.0-beta.1`. |
| `author`, `description`, `category` | non | Affichés dans le panneau « Ajouter un widget » et les réglages. |
| `entry` | non | Page d'entrée, relative au dossier (`index.html` par défaut). |
| `icon` | non | Image (chemin relatif) affichée dans les listes. |
| `defaultSize` | conseillé | Taille à l'ajout, en pixels indépendants de l'échelle (DIP), de 40 à 4000 (300 × 200 si absente). |
| `minSize`, `maxSize` | non | Bornes du redimensionnement. Par défaut : min = 120 × 80 (ou la taille par défaut si elle est plus petite), max = 1600 × 1200 (ou plus si la taille par défaut le demande). `defaultSize` doit être comprise entre les deux. |
| `resizable` | non | `true` par défaut. |
| `permissions` | non | Liste des permissions demandées (voir ci-dessous). Une permission inconnue est ignorée avec un avertissement. |
| `networkHosts` | non | Avec `network` : hôtes autorisés (`api.exemple.com`, `*.exemple.com`, `exemple.com:8443`). Sans cette liste, toute adresse HTTPS/WSS est autorisée. |
| `minAppVersion` | non | Version minimale de Haayaa requise. |

Un manifeste invalide empêche l'installation ; le message indique le champ en cause.

## Permissions

Sans permission, un widget ne peut qu'afficher son contenu, enregistrer dans son propre stockage web (localStorage,
IndexedDB : propre à chaque instance) et utiliser `app.log`, `app.permissions` et les informations d'état.

| Permission | Titre montré à l'utilisateur | Donne accès à |
|---|---|---|
| `system.read` | Informations système | `app.system` : processeur, mémoire, GPU, disques, réseau, batterie (mise à jour chaque seconde) |
| `network` | Accès à Internet | `fetch`, `XMLHttpRequest`, `WebSocket`, images distantes en HTTPS/WSS |
| `storage` | Stockage local | `app.storage` : stockage clé/valeur propre à l'instance, conservé par l'application (5 Mo) |
| `theme.read` | Couleurs du fond d'écran | `app.theme.get()` et la palette `--app-palette-*` extraite du fond d'écran |
| `notifications` | Notifications | `app.notifications` : notifications immédiates ou programmées (7 jours au plus) |
| `media` | Contrôle multimédia | `app.media` : titre en cours, pochette, commandes lecture/pause/suivant/précédent |
| `calendars.read` | Vos agendas | `app.calendars` : événements des agendas que l'utilisateur a ajoutés dans Haayaa (lien iCal ou fichier .ics) ; jamais leurs adresses |
| `hue` | Lumières Philips Hue | `app.hue` : état et commande des lumières (pont Hue) et de leur synchronisation (application Hue Sync) ; jamais la clé ni l'adresse du pont |

L'utilisateur accepte ou refuse **chaque** permission à l'installation, et peut changer d'avis ensuite (le widget est
alors rechargé). Un appel sans la permission échoue avec l'erreur `permission_denied`, vérifiée par l'application et
non par le JavaScript : prévoyez toujours le cas du refus.

```js
if (app.permissions.has('system.read')) {
  app.system.subscribe((s) => render(s));
} else {
  W.permissionNotice(W.$('#content'), 'Informations système', 'Autorisez « Informations système » dans les réglages.');
}
```

## L'API `window.app`

Toutes les méthodes qui contactent l'application renvoient une **promesse**. En cas d'échec, l'erreur a une
propriété `code` : `permission_denied`, `invalid_params`, `quota_exceeded`, `method_not_found`, `unavailable`,
`rate_limited` ou `internal_error`.

### Cycle de vie et état

| Membre | Description |
|---|---|
| `app.ready` | Promesse résolue quand l'état initial (thème, permissions, taille) est reçu. `W.ready(fn)` l'attend pour vous. |
| `app.widget` | `{ id, instanceId, name, version, resizable, builtIn }`. Plusieurs instances d'un même widget ont des `instanceId` différents. |
| `app.state` | Copie de l'état : `theme`, `editMode`, `size { width, height }`, `permissions`, `grid`… |
| `app.editMode` | Vrai pendant le mode édition. |
| `app.locale` | Langue de l'utilisateur (ex. `fr-FR`). |
| `app.version` | Version de Haayaa. |
| `app.on(nom, fn)` | Abonnement à un évènement ; renvoie une fonction de désabonnement. `app.off(nom, fn)` existe aussi. |

Évènements : `state` (tout changement d'état), `theme` (thème ou couleurs), `editmode` (`true`/`false`),
`resize` (`{ width, height }`).

### `app.system` — permission `system.read`

```js
const snapshot = await app.system.get();
const stop = app.system.subscribe((s) => {
  console.log(s.cpu.usage, s.memory.usage);
}); // appeler stop() pour se désabonner
```

| Champ | Contenu |
|---|---|
| `cpu` | `name`, `logicalProcessors`, `usage` (%), `cores` (% par cœur logique), `speedMHz` |
| `memory` | `total`, `used`, `available` (octets), `usage` (%) |
| `gpus[]` | `name`, `usage` (% ou `null`), `memoryUsed`, `memoryTotal` (octets) |
| `disks[]` | `name` (`C:`), `label`, `format`, `total`, `free` (octets), `usage` (%) — relu toutes les 10 s |
| `diskIo` | `readBytesPerSec`, `writeBytesPerSec`, `activeTime` (%) |
| `network` | `downloadBytesPerSec`, `uploadBytesPerSec`, `interfaces[]` |
| `battery` | `present`, `percent`, `charging`, `pluggedIn`, `remainingSeconds`, `batterySaver` |

### `app.storage` — permission `storage`

Stockage clé/valeur propre à **chaque instance** (deux exemplaires du même widget ont chacun le leur), enregistré par
l'application. Valeurs : tout ce qui se sérialise en JSON. Clés de 1 à 256 caractères, 5 Mo par instance.

```js
await app.storage.set('config', { city: 'Lyon', unit: 'C' });
const config = await app.storage.get('config', { city: 'Paris', unit: 'C' }); // valeur par défaut
await app.storage.remove('config');
const keys = await app.storage.keys();
const all = await app.storage.getAll();
await app.storage.clear();
```

`W.storage.get/set` fait la même chose mais se replie sur la mémoire si la permission est refusée.

### `app.theme`

```js
app.theme.mode;                       // 'dark' ou 'light' (toujours disponible)
app.theme.current;                    // { accent, accentText, tint, text, textMuted, cardOpacity, radius, blur, … }
app.theme.onChange((theme) => {});    // changement de thème ou de couleurs
const t = await app.theme.get();      // permission theme.read : palette du fond d'écran
// t.wallpaper = { available, accent, colors: [{ color: '#1b2222', weight: 0.31 }, …] }, t.systemAccent, …
```

### `app.notifications` — permission `notifications`

```js
await app.notifications.show({ title: 'Minuteur', body: 'Temps écoulé !' });
// Programmée : fiable même si la page est mise en veille. « id » permet de la remplacer ou de l'annuler.
await app.notifications.schedule({ id: 'pause', delay: 25 * 60 * 1000, title: 'Pomodoro', body: 'C\u2019est la pause.' });
await app.notifications.schedule({ id: 'rdv', at: Date.parse('2027-01-04T09:00'), title: 'Rendez-vous', body: '…' });
await app.notifications.cancel('pause');
```

### `app.media` — permission `media`

```js
const m = await app.media.get(); // null si aucune lecture en cours
// { title, artist, album, appName, status: 'playing' | 'paused' | 'stopped' | …, canPlay, canPause, canNext,
//   canPrevious, positionSeconds, durationSeconds, updatedAt, thumbnail (data URL) }
const stop = app.media.subscribe((m) => render(m));
await app.media.control('playPause'); // play, pause, playPause, next, previous, stop
```

### `app.calendars` — permission `calendars.read`

Les agendas sont ajoutés par l'utilisateur dans **Réglages › Agendas** (lien iCal de Google Agenda, Outlook, iCloud…,
ou fichier .ics), et Haayaa les télécharge lui-même : un widget lit les événements, sans voir les adresses (souvent
secrètes) ni pouvoir en ajouter.

```js
const calendars = await app.calendars.list();
// [{ id, name, color: '#4F8CFF', visible, events, updated: '2026-12-21T14:05:00', error: false }]
const events = await app.calendars.events('2026-12-01', '2027-01-01'); // fin exclue, 400 jours au plus
// [{ title, location, start: '2026-12-24T18:30:00', end, allDay, calendar: id, color }] — heures locales, triées ;
// journée entière : start et end à minuit, end exclu. Répétitions, exceptions et fuseaux horaires déjà appliqués.
const stop = app.calendars.subscribe((list) => reload()); // agenda ajouté, retiré ou actualisé
await app.calendars.manage(); // ouvre Réglages › Agendas (au plus une fois toutes les 2 secondes)
```

Les dates s'analysent avec `new Date(event.start)` (format local, sans fuseau). `events()` accepte aussi des objets
`Date` (seule la date compte).

### `app.hue` — permission `hue`

Lumières Philips Hue : le pont (`bridge`) et l'application Hue Sync (`sync`), chacun avec son état
([mode d'emploi](README.md#widget-philips-hue)). Haayaa n'y est relié que pendant un abonnement : abonnez-vous avant
d'envoyer une commande.

```js
const stop = app.hue.subscribe((h) => render(h)); // à chaque changement, d'où qu'il vienne
const h = await app.hue.get();
// { bridge: { status, rooms: [{ id, name, lights, on, brightness, syncing, scenes: [{ id, name, active, colors }] }] },
//   sync: { status, mode, intensity, brightness } } — une partie manque tant qu'elle est inconnue

// Pont Hue
await app.hue.setLights(room.id, { on: true });        // ou { brightness: 60 } : allume la pièce si elle est éteinte
await app.hue.recallScene(scene.id);
await app.hue.link();                                  // l'utilisateur a une minute pour appuyer sur le bouton du pont
await app.hue.cancelLink();
await app.hue.unlink();                                // oublie le pont

// Hue Sync
await app.hue.start('music');                          // démarre dans ce mode, ou change de mode ; par défaut, le dernier
await app.hue.setIntensity('high');                    // pendant la synchronisation seulement
await app.hue.setBrightness(60);
await app.hue.stop();
await app.hue.open();                                  // affiche Hue Sync (au plus une fois toutes les 2 secondes)
```

| Champ | Valeurs |
|---|---|
| `bridge.status` | `none` (pas relié), `searching`, `press` (bouton du pont attendu), `notFound`, `expired` (bouton non pressé), `connecting`, `connected`, `unreachable` (injoignable, nouveaux essais en cours), `refused` (à relier de nouveau) |
| `rooms` | Pièces, puis zones, puis « Toute la maison » (s'il y a plusieurs pièces) ; en tête, celles que Hue Sync peut synchroniser. `syncing` : une synchronisation tient leurs lumières |
| `colors` | Quatre couleurs au plus, `#rrggbb` |
| `sync.status` | `ready` (à l'arrêt), `syncing`, ou, sans autre champ : `missing` (pas installé), `closed`, `starting`, `locked` (« Commande tierce » désactivée). `noBridge` : Hue Sync ne joint pas le pont |
| `mode` | `video`, `games`, `music`, ou `scenes` (annoncé, mais ne se commande pas) |
| `intensity` | `subtle`, `moderate`, `high`, `extreme` ; absente pour les scènes |
| `brightness` | De 0 à 100. Les appels rapprochés (curseur) sont permis : le dernier l'emporte |

Les commandes renvoient `true` une fois le changement confirmé, `false` si le pont ou Hue Sync n'est pas joignable ou ne
réagit pas. Éteindre ou choisir une scène arrête d'abord la synchronisation de la pièce.

### Journal

`app.log('message', objet)` écrit dans le journal de Haayaa (`%LOCALAPPDATA%\Haayaa\logs`). Les erreurs JavaScript
non gérées y sont aussi copiées automatiquement (20 au plus par chargement).

## Style et thème

L'application tient à jour, sur l'élément `<html>`, des variables CSS et des attributs que vous pouvez utiliser
même sans le SDK :

| Variable / attribut | Contenu |
|---|---|
| `--app-accent`, `--app-accent-text` | Couleur d'accent (Windows, choisie, ou extraite du fond d'écran) et couleur de texte lisible dessus |
| `--app-tint`, `--app-text`, `--app-text-muted` | Teinte des cartes, couleurs du texte |
| `--app-card-opacity`, `--app-radius` | Opacité des cartes et arrondi choisis dans les réglages |
| `--app-palette-0` … `--app-palette-5` | Palette du fond d'écran (permission `theme.read`) |
| `--app-backdrop-image`, `--app-backdrop-size`, `--app-backdrop-position` | Portion floutée du fond d'écran située derrière le widget (effet de verre) |
| `data-theme="dark|light"` | Thème courant |
| `data-app-edit="true|false"` | Mode édition |
| `data-app-blur="true|false"` | Effet de verre activé |
| `data-app-shadow="true|false"` | Ombre des widgets activée (Réglages › Apparence › Ombre) |

Le fond de la page est transparent : ce que vous ne dessinez pas laisse voir le bureau. Une ombre portée doit rester
dans la page : la fenêtre du widget est rectangulaire, et une ombre qui en dépasse est coupée net (bord rectangulaire
visible). `widget.css` laisse pour cela une marge transparente `--inset` (10 px) autour de la carte et règle `--shadow`
pour qu'elle s'éteigne dans cette marge ; si vous dessinez votre propre ombre, gardez décalage + flou ≤ marge, et
retirez-la quand `data-app-shadow="false"`.

Avec `widget.css`, enveloppez le contenu dans `<div class="card">` : vous obtenez la carte en verre dépoli, ses
marges et le thème. Classes disponibles : `.header`, `.title`, `.btn` (`.primary`, `.ghost`, `.danger`), `.icon-btn`
(`.big`, `.solid`), `.seg` (boutons segmentés, `.on` pour l'actif), `.field` (champ de saisie), `.check`, `.toggle`,
`.chip`, `.bar`, `.scroll`, `.sheet` (panneau de réglages glissant, `.open`), `.empty`, `.fade-in`, `.hidden`.
Variables utiles : `--accent`, `--text`, `--muted`, `--line`, `--fill`, `--hover`, `--danger`, `--success`,
`--warning`, `--radius`, `--inset`, `--shadow`.

## Utilitaires `W`

Fournis par `widget.js` :

| Utilitaire | Rôle |
|---|---|
| `W.ready(fn)` | Exécute `fn(app)` quand l'état initial est disponible |
| `W.$(sel)`, `W.$$(sel)` | `querySelector` / `querySelectorAll` (tableau) |
| `W.h(tag, attrs, ...enfants)` | Crée un élément (`class`, `text`, `html`, `style`, `on…`, attributs) |
| `W.icon(nom)` | Icône SVG (gear, plus, close, check, trash, play, pause, next, prev, reset, search, refresh, pin, calendar, timer, cpu…) ; `<i data-icon="nom">` est remplacé automatiquement |
| `W.fmt` | Formats selon la langue : `number`, `percent`, `bytes`, `rate`, `clock(ms)`, `time`, `date`, `ago`, `capitalize` |
| `W.storage.get/set` | Stockage (permission `storage`, sinon mémoire) |
| `W.debounce(fn, ms)` | Regroupe les appels (`.flush()` pour forcer) |
| `W.sparkline(canvas, séries, options)` | Mini-graphique |
| `W.sheet(el, { onOpen, onClose })` | Panneau de réglages (`open`, `close`, `toggle`, `isOpen`) |
| `W.permissionNotice(el, titre, détail)` | Message standard « permission non accordée » |
| `W.cssVar(nom)`, `W.withAlpha(couleur, a)` | Lecture d'une variable CSS, couleur avec transparence |
| `W.chime(n)` | Petit carillon (fin de minuteur) |

## Taille, redimensionnement et mode édition

- La taille et la position sont gérées par Haayaa : en mode édition, l'utilisateur déplace et redimensionne le
  widget dans les bornes du manifeste. Votre page occupe toute la surface du widget.
- Adaptez la mise en page avec les **requêtes de conteneur** (`container-type: size` sur la carte, unités `cqw`,
  `cqh`) ou l'évènement `resize`.
- En mode édition, `widget.css` désactive les clics sur la carte (pour que le glisser fonctionne) ; hors mode
  édition, vos boutons et champs fonctionnent normalement.
- La page peut être mise en veille quand le widget est entièrement recouvert par des fenêtres : n'utilisez pas les
  minuteries JavaScript pour des échéances importantes (préférez `app.notifications.schedule`) et recalculez l'état
  à partir de l'heure (`Date.now()`) plutôt que de compter des intervalles.

## Réseau

- Sans la permission `network`, aucune requête ne sort : le widget tourne dans un environnement dont le trafic est
  coupé, et la politique de sécurité du contenu n'autorise que ses propres fichiers.
- Avec la permission, seules les adresses **HTTPS** et **WSS** sont autorisées (pas de HTTP en clair), et uniquement
  les hôtes de `networkHosts` s'il est présent. Déclarez-le : l'utilisateur voit ainsi à quels serveurs le widget
  parle, et une faille dans votre code ne peut pas envoyer de données ailleurs.
- Les serveurs doivent accepter les requêtes CORS depuis l'origine `https://widget.haayaa.example`.
- Pas de clé d'API secrète dans un widget : son code est lisible par l'utilisateur.

## Empaqueter et installer

- **Archive .zip** : `manifest.json` à la racine de l'archive, ou dans un unique dossier de premier niveau.
  64 Mo et 4 000 fichiers au plus.
- **Installation** : Réglages › Widgets › Installer un widget… (archive `.zip` ou `manifest.json` d'un dossier). Le
  manifeste est validé, les permissions sont présentées à l'utilisateur, puis le widget est copié dans
  `%APPDATA%\Haayaa\widgets\<id>\`.
- **Mise à jour** : installez la nouvelle version avec le même `id` ; elle remplace l'ancienne (les données de
  stockage des instances sont conservées). Une nouvelle permission demandée est soumise à l'utilisateur.
- **Désinstallation** : Réglages › Widgets.
- **Galerie** : pour que votre widget apparaisse dans l'onglet « Disponibles » de Haayaa, proposez-le par une pull request dans
  le dossier [`gallery/`](../gallery/README.md).

## Déboguer

- **Mode développeur** (Réglages › Général) : F12 dans un widget ouvre les outils de développement de Chromium ;
  le journal devient détaillé.
- **Journal** : `%LOCALAPPDATA%\Haayaa\logs\haayaa-AAAAMMJJ.log` (erreurs JavaScript préfixées par `[widget:<id>]`,
  messages de `app.log`).
- **Données isolées** : lancez une seconde instance avec `Haayaa.exe --data-dir C:\temp\essai` pour tester sans
  toucher à votre disposition ni à vos réglages.
- **Tests automatisés** : les widgets intégrés ont chacun un scénario
  (`src/App.Host/Runtime/diagnostics/scenarios/<dossier>.js`) exécuté par `Haayaa.exe --widget-tests`. Ces
  scénarios montrent comment piloter un widget (clics, saisie) et vérifier son affichage.

## Bonnes pratiques

- **Sobriété** : le widget reste affiché en permanence. Pas de boucle d'animation continue ; utilisez les
  abonnements (`subscribe`) plutôt que des interrogations répétées ; arrêtez ce qui n'est pas visible.
- **Refus de permission** : le widget doit rester utile ou expliquer ce qui manque (`W.permissionNotice`).
- **Hors ligne** : gardez les dernières données (stockage) et affichez leur date ; réessayez plus tard.
- **Lisibilité** : testez les thèmes clair et sombre, sur un fond d'écran clair et sur un fond sombre, et les petites
  tailles (`minSize`).
- **Mouvement réduit** : respectez `@media (prefers-reduced-motion: reduce)`.
- **Données personnelles** : n'envoyez rien qui ne soit nécessaire au service et décrivez-le dans `description`.

Avant de distribuer un widget : manifeste valide, `networkHosts` renseigné si `network` est demandé, permissions
réduites au strict nécessaire, essai avec chaque permission refusée, essai à la taille minimale et maximale.
