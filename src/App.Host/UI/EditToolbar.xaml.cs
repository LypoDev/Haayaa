using System.Windows;
using Haayaa.Native.Monitors;

namespace Haayaa.Host.UI;

/// <summary>Barre d'outils du mode édition, en haut de l'écran principal (toujours visible pendant l'édition).</summary>
public partial class EditToolbar : Window
{
    private DisplayMonitor? _monitor;

    public EditToolbar()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Reposition();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Reposition);
    }

    public event Action? AddRequested;

    public event Action<bool>? SnapChanged;

    public event Action? UndoRequested;

    public event Action? SettingsRequested;

    public event Action? DoneRequested;

    /// <summary>Affiche la barre en haut de l'écran indiqué.</summary>
    public void ShowOn(DisplayMonitor monitor, bool snap, bool canUndo, string? undoName, string hotKey)
    {
        _monitor = monitor;
        Update(snap, canUndo, undoName);
        DoneButton.ToolTip = $"Quitter le mode édition ({hotKey} ou Échap)";
        if (!IsVisible)
        {
            // Création hors écran puis placement exact en pixels physiques sur l'écran voulu.
            Left = -10000;
            Top = -10000;
            Show();
        }

        Reposition();
    }

    public void Update(bool snap, bool canUndo, string? undoName)
    {
        SnapToggle.IsChecked = snap;
        UndoButton.IsEnabled = canUndo;
        UndoButton.ToolTip = canUndo && undoName is not null ? $"Rétablir « {undoName} »" : "Aucun widget retiré à rétablir";
    }

    private void Reposition()
    {
        if (_monitor is not null && IsVisible)
        {
            WindowPositioning.PlaceTopCenter(this, _monitor, 0);
        }
    }

    private void OnAdd(object sender, RoutedEventArgs e) => AddRequested?.Invoke();

    private void OnSnapChanged(object sender, RoutedEventArgs e) => SnapChanged?.Invoke(SnapToggle.IsChecked == true);

    private void OnUndo(object sender, RoutedEventArgs e) => UndoRequested?.Invoke();

    private void OnSettings(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    private void OnDone(object sender, RoutedEventArgs e) => DoneRequested?.Invoke();
}
