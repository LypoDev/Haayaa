using System.Diagnostics;
using System.Windows;
using Haayaa.Core;
using Haayaa.Core.Permissions;
using Haayaa.Core.Settings;
using Haayaa.Host.Services;

namespace Haayaa.Host.UI;

/// <summary>
/// Accueil du premier lancement (montré aussi une fois après la mise à jour qui l'a introduit) : ce que Haayaa change
/// sur le bureau, ce qu'il contacte sur Internet (mises à jour sur GitHub, météo sur Open-Meteo) et les choix
/// correspondants, appliqués aussitôt : chaque connexion que l'utilisateur n'a pas demandée se désactive ici.
/// </summary>
public partial class WelcomeWindow : Window
{
    /// <summary>Politique de signature du code et de confidentialité, sur le dépôt.</summary>
    public const string PolicyUrl = AppInfo.RepositoryUrl + "/blob/main/CODE_SIGNING_POLICY.md";

    /// <summary>Widget Météo intégré : seul widget placé d'office qui contacte un service en ligne.</summary>
    private const string WeatherWidget = "haayaa.weather";

    private readonly AppHost _app;
    private readonly SettingsStore _settings;

    public WelcomeWindow(AppHost app)
    {
        InitializeComponent();
        WindowTheme.Apply(this);
        _app = app;
        _settings = app.Settings;

        Heading.Text = $"Bienvenue dans {AppInfo.DisplayName}";
        WidgetsRow.Description = $"Pour les déplacer, les redimensionner ou en ajouter : {app.EditHotKey.ToDisplayString()}, " +
                                 "ou clic droit sur le dock › Mode édition des widgets.";

        var s = _settings.Current;
        ReplaceToggle.IsChecked = s.Dock.Enabled && s.Dock.ReplaceTaskbar;
        WinKeyToggle.IsChecked = s.Dock.Enabled && s.Dock.UseLauncher && s.Dock.WinKeyOpensLauncher;
        StartupToggle.IsChecked = s.General.StartWithWindows;
        UpdatesToggle.IsChecked = s.General.CheckForUpdates;
        // Sans décision, la permission d'un widget intégré lui est accordée au chargement : la météo est alors active.
        WeatherToggle.IsChecked = app.Permissions.GetDecision(WeatherWidget, WidgetPermissions.Network) != false;
    }

    private void OnReplaceChanged(object sender, RoutedEventArgs e)
    {
        var on = ReplaceToggle.IsChecked == true;
        _settings.Update(s =>
        {
            s.Dock.ReplaceTaskbar = on;
            if (on)
            {
                s.Dock.Enabled = true;
            }
        });
    }

    private void OnWinKeyChanged(object sender, RoutedEventArgs e)
    {
        var on = WinKeyToggle.IsChecked == true;
        _settings.Update(s =>
        {
            s.Dock.WinKeyOpensLauncher = on;
            if (on)
            {
                s.Dock.Enabled = true;
                s.Dock.UseLauncher = true;
            }
        });
    }

    private void OnStartupChanged(object sender, RoutedEventArgs e)
    {
        var wanted = StartupToggle.IsChecked == true;
        if (!StartupRegistration.SetEnabled(wanted))
        {
            StartupToggle.IsChecked = !wanted;
        }

        _settings.Update(s => s.General.StartWithWindows = StartupToggle.IsChecked == true);
    }

    private void OnUpdatesChanged(object sender, RoutedEventArgs e) =>
        _settings.Update(s => s.General.CheckForUpdates = UpdatesToggle.IsChecked == true);

    /// <summary>Accorde ou retire au widget Météo l'accès à Internet (décision enregistrée, le widget est rechargé).</summary>
    private void OnWeatherChanged(object sender, RoutedEventArgs e) =>
        _app.Permissions.Set(WeatherWidget, WidgetPermissions.Network, WeatherToggle.IsChecked == true);

    private void OnPrivacy(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(PolicyUrl) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Aucun navigateur : rien à faire.
        }
    }

    private void OnOpenSettings(object sender, RoutedEventArgs e)
    {
        Close();
        _app.ShowSettings();
    }

    private void OnStart(object sender, RoutedEventArgs e) => Close();
}
