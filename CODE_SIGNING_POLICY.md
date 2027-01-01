# Code signing policy

Politique de signature du code et de confidentialité de Haayaa. *An English summary follows.*

## Signature

Les versions de Haayaa ne sont pas encore signées numériquement : Windows peut afficher un avertissement SmartScreen
au lancement de l'installateur. Haayaa demande à bénéficier de la signature gratuite que la SignPath Foundation offre
aux projets open source. Une fois cette signature en place, les versions publiées porteront la mention :

> Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org)

Seuls les fichiers construits à partir de ce dépôt sont signés. Les composants tiers livrés avec Haayaa (voir
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)) gardent la signature de leur éditeur.

## Construction des versions

- Chaque version est construite par GitHub Actions, sur les machines de GitHub, à partir de son étiquette `vX.Y.Z`
  dans ce dépôt : le flux [Publication](.github/workflows/release.yml) exécute les tests, puis
  [build/package.ps1](build/package.ps1) produit l'installateur et la version portable. Aucun fichier publié n'est
  construit sur un poste personnel.
- Chaque demande de signature est approuvée à la main, version par version.

## Rôles

| Rôle | Membres |
|---|---|
| Auteurs (*committers*) et relecteurs (*reviewers*) | [LypoDev](https://github.com/LypoDev), mainteneur |
| Approbateurs (*approvers*) | [LypoDev](https://github.com/LypoDev) |

Les contributions extérieures passent par des pull requests, relues par le mainteneur avant toute fusion. Les comptes
qui publient ou signent les versions sont protégés par l'authentification multifacteur.

## Vie privée

Haayaa ne collecte aucune donnée personnelle : ni compte, ni télémétrie, ni statistiques d'utilisation. Il ne
transmet d'informations à d'autres systèmes que dans les cas suivants :

| Service | Quand | Ce qui est envoyé | Pour le désactiver |
|---|---|---|---|
| GitHub (`api.github.com`, `github.com` et ses serveurs de fichiers) | Version installée ou portable : 2 minutes après le démarrage, puis toutes les 12 heures | Une demande de la liste des versions de Haayaa, puis le téléchargement de la nouvelle version s'il y en a une | Écran d'accueil du premier lancement, ou Réglages › À propos |
| GitHub (`raw.githubusercontent.com`) | Quand vous ouvrez l'onglet « Disponibles » des widgets ; si vous en avez installé un, aussi toutes les 12 heures et quand vous ouvrez Réglages › Widgets | Une demande de la liste des widgets, puis le téléchargement de ceux que vous installez ou de leur nouvelle version | Ne pas ouvrir cet onglet ; la vérification toutes les 12 heures se coupe dans Réglages › À propos |
| Open-Meteo (`api.open-meteo.com`, `geocoding-api.open-meteo.com`) | Widget Météo : à l'affichage puis toutes les 20 minutes, et pendant une recherche de ville | Les coordonnées de la ville choisie (Paris au départ), le texte de la recherche de ville | Écran d'accueil (« Météo en ligne »), Réglages › Widgets › Météo (« Accès à Internet »), ou retrait du widget |
| Les agendas que vous ajoutez (Google, Microsoft, Apple…) | Au démarrage puis toutes les heures | Une demande du lien iCal que vous avez collé | Réglages › Agendas › Retirer |
| Votre pont Philips Hue, sur le réseau local | Si vous le reliez, tant que le widget Philips Hue est sur le bureau | Les commandes de vos lumières | Roue dentée du widget › Oublier, ou retrait du widget |
| Philips Hue (`discovery.meethue.com`) | Seulement quand vous reliez le pont, si la recherche sur le réseau local échoue | Une demande de l'adresse locale des ponts de votre connexion | Ne pas relier de pont |
| Les services d'un widget tiers | Selon le widget, et seulement si vous lui accordez « Accès à Internet » | Ce que le widget envoie, uniquement vers les serveurs déclarés dans son manifeste | Réglages › Widgets |

Comme pour toute page web, ces services voient l'adresse IP de l'ordinateur. Leurs propres règles s'appliquent :
[GitHub](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement),
[Open-Meteo](https://open-meteo.com/en/terms), [Philips Hue](https://www.philips-hue.com), et celles du fournisseur de
chaque agenda.

Les liens des agendas, souvent secrets, restent sur l'ordinateur : les widgets n'en voient que les événements, et le
journal de Haayaa ne garde que le nom du serveur. La clé que le pont Hue remet à Haayaa est chiffrée par Windows pour
votre compte, et les échanges avec l'application Hue Sync ne sortent pas de l'ordinateur.

Les widgets s'affichent avec Microsoft Edge WebView2, un composant de Windows dont les échanges avec Microsoft suivent
les réglages de confidentialité de Windows.

## Ce que Haayaa change sur l'ordinateur

Haayaa s'installe pour l'utilisateur courant, sans droits administrateur. L'écran d'accueil du premier lancement
présente, avec un interrupteur pour chacun :

- le dock, qui masque la barre des tâches de Windows tant que Haayaa fonctionne (elle revient dès qu'il s'arrête) ;
- la touche Windows, qui ouvre le lanceur de Haayaa au lieu du menu Démarrer ;
- le démarrage avec Windows (entrée dans la liste des programmes lancés à l'ouverture de session) ;
- les mises à jour automatiques et la météo en ligne.

Haayaa se désinstalle depuis Paramètres › Applications › Applications installées : il se ferme, rétablit la barre des
tâches et retire son lancement avec Windows. La version portable se supprime avec son dossier, après avoir coupé « Démarrer avec Windows » dans ses réglages.

## In English

- **Signing**: Haayaa releases are not signed yet. Haayaa is applying for free code signing from the SignPath
  Foundation. Once in place, releases will state: "Free code signing provided by SignPath.io, certificate by SignPath
  Foundation". Only files built from this repository are signed.
- **Builds**: every release is built by GitHub Actions from its `vX.Y.Z` tag ([release workflow](.github/workflows/release.yml)),
  never on a personal machine. Each signing request is approved manually.
- **Roles**: committers, reviewers and approvers: [LypoDev](https://github.com/LypoDev), maintainer. Outside
  contributions go through pull requests reviewed before merging. Accounts used to publish or sign releases use
  multi-factor authentication.
- **Privacy**: this program will not transfer any information to other networked systems unless specifically
  requested by the user or the person installing or operating it, except for the update check on GitHub (Haayaa itself,
  and widgets the user downloaded from its gallery) and the weather widget (Open-Meteo), both described above and both
  switchable off on the first-run screen. The widget gallery is fetched when the user opens it. Calendar links are only
  contacted once the user adds them, and a Philips Hue bridge once the user links it (on the local network; its address
  may be looked up at discovery.meethue.com during linking). There is no telemetry and no account.
- **System changes**: per-user install without administrator rights. The dock hides the Windows taskbar while Haayaa
  runs, the Windows key opens Haayaa's launcher, and Haayaa can start with Windows: each one is shown with an on/off
  switch on the first-run screen. Uninstall from Windows Settings › Apps, which restores the taskbar.
