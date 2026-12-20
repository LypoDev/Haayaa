# Haayaa

Bureau vivant pour Windows 10 et 11 : des widgets interactifs affichés **sur le fond d'écran, derrière les
fenêtres**, et un **dock qui remplace la barre des tâches** (lanceur d'applications au centre de l'écran, réseau, son,
batterie, applications en arrière-plan).

- 8 widgets intégrés : horloge, moniteur système, calendrier, minuteur/chronomètre/Pomodoro, tâches, météo, notes,
  lecteur multimédia.
- Widgets en HTML/CSS/JS, chacun dans son propre WebView2 isolé, avec des permissions accordées une par une.
- Mode édition (Ctrl+Alt+E), grille magnétique, disposition enregistrée par écran, multi-écran et DPI par écran.

```powershell
dotnet build Haayaa.sln
dotnet run --project src/App.Host
```

Documentation : [docs/README.md](docs/README.md) · Créer un widget : [docs/guide-widgets.md](docs/guide-widgets.md)
