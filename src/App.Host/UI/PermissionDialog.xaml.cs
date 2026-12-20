using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using Haayaa.Core.Permissions;
using Haayaa.Core.Widgets;

namespace Haayaa.Host.UI;

/// <summary>Une permission affichée dans la boîte de dialogue, avec la décision de l'utilisateur.</summary>
public sealed class PermissionChoice : INotifyPropertyChanged
{
    private bool _granted;

    public PermissionChoice(PermissionInfo info, bool granted)
    {
        Info = info;
        _granted = granted;
    }

    public PermissionInfo Info { get; }

    public string Id => Info.Id;

    public string Title => Info.Title;

    public string Description => Info.Description;

    public string Glyph => Info.Glyph;

    public Visibility SensitiveVisibility => Info.Sensitive ? Visibility.Visible : Visibility.Collapsed;

    public bool Granted
    {
        get => _granted;
        set
        {
            if (_granted != value)
            {
                _granted = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StateText));
            }
        }
    }

    public string StateText => _granted ? "Autorisée" : "Refusée";

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Boîte de dialogue des permissions : à l'installation d'un widget (l'utilisateur accepte ou refuse
/// chaque permission demandée) et plus tard pour modifier ces choix.
/// </summary>
public partial class PermissionDialog : Window
{
    private readonly List<PermissionChoice> _choices;

    public PermissionDialog(WidgetPackage package, bool isInstall, IReadOnlyDictionary<string, bool>? current = null,
        WidgetPackage? previousVersion = null)
    {
        InitializeComponent();
        WindowTheme.Apply(this);
        Package = package;

        var m = package.Manifest;
        WidgetName.Text = m.Name;
        var meta = $"par {(string.IsNullOrWhiteSpace(m.Author) ? "auteur inconnu" : m.Author)} · version {m.Version}";
        if (previousVersion is not null && previousVersion.Manifest.Version != m.Version)
        {
            meta += $" (mise à jour depuis {previousVersion.Manifest.Version})";
        }

        WidgetMeta.Text = meta;
        Description.Text = string.IsNullOrWhiteSpace(m.Description) ? "Aucune description fournie." : m.Description;
        Heading.Text = isInstall ? (previousVersion is null ? "INSTALLATION D'UN WIDGET" : "MISE À JOUR D'UN WIDGET") : "AUTORISATIONS";
        Title = isInstall ? $"Installer « {m.Name} »" : $"Autorisations de « {m.Name} »";
        ConfirmButton.Content = isInstall ? (previousVersion is null ? "Installer" : "Mettre à jour") : "Enregistrer";
        IconLetter.Text = m.Name.Length > 0 ? char.ToUpperInvariant(m.Name[0]).ToString() : "?";
        IconImage.Source = WidgetIcons.Load(package);

        // Par défaut : décision existante, sinon « autorisée » (l'utilisateur décoche ce qu'il refuse).
        _choices = m.Permissions
            .Where(WidgetPermissions.IsKnown)
            .Distinct(StringComparer.Ordinal)
            .Select(p => new PermissionChoice(WidgetPermissions.Describe(p),
                current is not null && current.TryGetValue(p, out var g) ? g : true))
            .ToList();

        PermissionList.ItemsSource = _choices;
        if (_choices.Count == 0)
        {
            NoPermissions.Visibility = Visibility.Visible;
            ListTitle.Text = "Autorisations";
        }

        var unknown = m.Permissions.Where(p => !WidgetPermissions.IsKnown(p)).ToList();
        if (unknown.Count > 0)
        {
            Footnote.Text += $"\nPermissions inconnues ignorées : {string.Join(", ", unknown)}.";
        }
    }

    public WidgetPackage Package { get; }

    /// <summary>Décisions de l'utilisateur (permission → accordée), après validation.</summary>
    public IReadOnlyDictionary<string, bool> Decisions =>
        _choices.ToDictionary(c => c.Id, c => c.Granted, StringComparer.Ordinal);

    /// <summary>Choix modifiables par code (tests).</summary>
    public IReadOnlyList<PermissionChoice> Choices => _choices;

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
