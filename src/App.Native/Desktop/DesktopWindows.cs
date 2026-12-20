using Haayaa.Native.Interop;

namespace Haayaa.Native.Desktop;

/// <summary>Structure de fenêtres du bureau détectée.</summary>
public enum DesktopStructure
{
    Unknown = 0,

    /// <summary>
    /// Structure classique (Windows 10, Windows 11 avant 24H2) : après le message 0x052C, SHELLDLL_DefView est déplacé
    /// dans un WorkerW de premier niveau ; le WorkerW cible (fond d'écran) est la fenêtre sœur suivante.
    /// </summary>
    Legacy = 1,

    /// <summary>
    /// Windows 11 24H2 et suivants : SHELLDLL_DefView reste enfant de Progman et le WorkerW est créé
    /// comme enfant de Progman, derrière SHELLDLL_DefView.
    /// </summary>
    ProgmanChildWorkerW = 2,

    /// <summary>Repli : aucun WorkerW n'a pu être obtenu, on s'accroche directement à Progman derrière les icônes.</summary>
    ProgmanOnly = 3,
}

/// <summary>Couche du bureau dans laquelle les widgets sont affichés.</summary>
public enum DesktopLayer
{
    /// <summary>Entre le fond d'écran et les icônes du bureau.</summary>
    BehindIcons,

    /// <summary>Au-dessus des icônes du bureau (mais toujours derrière les fenêtres normales).</summary>
    AboveIcons,
}

/// <summary>Handles des fenêtres de l'Explorateur qui composent le bureau.</summary>
public sealed class DesktopWindows
{
    /// <summary>Fenêtre « Program Manager » (classe Progman).</summary>
    public required IntPtr Progman { get; init; }

    /// <summary>Fenêtre SHELLDLL_DefView qui contient la vue des icônes.</summary>
    public required IntPtr DefView { get; init; }

    /// <summary>Parent de SHELLDLL_DefView (WorkerW en structure classique, Progman en 24H2+).</summary>
    public required IntPtr IconHost { get; init; }

    /// <summary>WorkerW qui affiche le fond d'écran, derrière les icônes (ou Progman en repli).</summary>
    public required IntPtr WallpaperHost { get; init; }

    /// <summary>Liste des icônes (SysListView32 « FolderView »), peut être nulle.</summary>
    public required IntPtr ListView { get; init; }

    public required DesktopStructure Structure { get; init; }

    /// <summary>PID du processus explorer.exe propriétaire du bureau.</summary>
    public required uint ExplorerProcessId { get; init; }

    /// <summary>Vrai si toutes les fenêtres existent encore.</summary>
    public bool IsValid =>
        User32.IsWindow(Progman) && User32.IsWindow(DefView) && User32.IsWindow(IconHost) && User32.IsWindow(WallpaperHost);

    /// <summary>Indique si une fenêtre de premier niveau appartient au bureau.</summary>
    public bool IsDesktopRoot(IntPtr root) => root != IntPtr.Zero && (root == Progman || root == IconHost || root == WallpaperHost);

    /// <summary>Description lisible pour le journal.</summary>
    public string Describe()
    {
        var kind = Structure switch
        {
            DesktopStructure.Legacy => "structure classique (WorkerW frère de la fenêtre contenant SHELLDLL_DefView)",
            DesktopStructure.ProgmanChildWorkerW => "structure Windows 11 24H2+ (WorkerW enfant de Progman)",
            DesktopStructure.ProgmanOnly => "repli Progman (aucun WorkerW disponible)",
            _ => "inconnue",
        };
        return $"Bureau : {kind} — Progman=0x{Progman:X}, DefView=0x{DefView:X}, hôte des icônes=0x{IconHost:X}, " +
               $"hôte du fond d'écran=0x{WallpaperHost:X} (visible={User32.IsWindowVisible(WallpaperHost)}), " +
               $"ListView=0x{ListView:X}, explorer PID={ExplorerProcessId}";
    }
}
