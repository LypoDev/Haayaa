using System.Diagnostics;
using System.Windows.Automation;

namespace Haayaa.TrayMenuCheck;

/// <summary>Barre des tâches de Windows 11, lue par UI Automation : icônes de notification et volet des icônes cachées.</summary>
internal static class Taskbar
{
    private const string IconName = "Haayaa";
    private static readonly string[] ChevronNames = ["hidden icons", "icônes cachées"];

    /// <summary>Volet des icônes cachées (zéro s'il est fermé).</summary>
    public static IntPtr Overflow
    {
        get
        {
            var h = Native.FindWindow("TopLevelWindowForOverflowXamlIsland", null);
            return h != IntPtr.Zero && Native.IsWindowVisible(h) ? h : IntPtr.Zero;
        }
    }

    /// <summary>Barre des tâches de l'Explorateur, même masquée : le dock qui la remplace en déclare une aussi.</summary>
    public static IntPtr Main
    {
        get
        {
            var explorer = Native.PidOf(Native.GetShellWindow());
            var h = IntPtr.Zero;
            do
            {
                h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null);
            }
            while (h != IntPtr.Zero && Native.PidOf(h) != explorer);
            return h;
        }
    }

    /// <summary>Position de l'icône de Haayaa, dans la barre ou dans les icônes cachées (volet ouvert au besoin).</summary>
    public static (int X, int Y) FindIcon(bool hidden)
    {
        if (hidden)
        {
            OpenOverflow();
        }

        var window = hidden ? Overflow : Main;
        foreach (var (name, x, y) in Items(window, ControlType.Button))
        {
            if (name.StartsWith(IconName, StringComparison.OrdinalIgnoreCase) && name.Contains("bureau vivant", StringComparison.OrdinalIgnoreCase))
            {
                return (x, y);
            }
        }

        Describe(window);
        throw new InvalidOperationException("icône de Haayaa introuvable " + (hidden ? "dans les icônes cachées" : "dans la barre des tâches"));
    }

    /// <summary>Ferme le volet des icônes cachées : Échap s'il a le clavier, sinon sa flèche.</summary>
    public static void CloseOverflow()
    {
        for (var i = 0; i < 3 && Overflow != IntPtr.Zero; i++)
        {
            if (Native.GetForegroundWindow() == Overflow)
            {
                Native.Press(Native.VK_ESCAPE);
            }
            else
            {
                ClickChevron();
            }

            Thread.Sleep(500);
        }
    }

    /// <summary>Éléments d'une fenêtre (nom et centre).</summary>
    public static List<(string Name, int X, int Y)> Items(IntPtr window, ControlType type)
    {
        var list = new List<(string, int, int)>();
        if (window == IntPtr.Zero)
        {
            return list;
        }

        foreach (AutomationElement e in AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants,
                     new PropertyCondition(AutomationElement.ControlTypeProperty, type)))
        {
            try
            {
                var r = e.Current.BoundingRectangle;
                if (!r.IsEmpty && r.Width > 0)
                {
                    list.Add((e.Current.Name, (int)(r.X + (r.Width / 2)), (int)(r.Y + (r.Height / 2))));
                }
            }
            catch (ElementNotAvailableException)
            {
                // Élément retiré entre-temps.
            }
        }

        return list;
    }

    /// <summary>Entrée du menu qui a le clavier.</summary>
    public static string? Selection(IntPtr menu) => menu == IntPtr.Zero ? null
        : AutomationElement.FromHandle(menu).FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true))?.Current.Name;

    private static void OpenOverflow()
    {
        if (Overflow != IntPtr.Zero)
        {
            return;
        }

        ClickChevron();
        var wait = Stopwatch.StartNew();
        while (Overflow == IntPtr.Zero)
        {
            if (wait.ElapsedMilliseconds > 3000)
            {
                throw new InvalidOperationException("le volet des icônes cachées ne s'ouvre pas");
            }

            Thread.Sleep(20);
        }

        Thread.Sleep(600); // fin de son animation
    }

    private static void ClickChevron()
    {
        var chevron = Items(Main, ControlType.Button).FirstOrDefault(b => ChevronNames.Any(n => b.Name.Contains(n, StringComparison.OrdinalIgnoreCase)));
        if (chevron.Name is null)
        {
            Describe(Main);
            throw new InvalidOperationException("flèche des icônes cachées introuvable");
        }

        Native.Click(chevron.X, chevron.Y);
    }

    private static void Describe(IntPtr window)
    {
        Console.WriteLine($"  {Native.Describe(window)} :");
        foreach (var (name, x, y) in Items(window, ControlType.Button))
        {
            Console.WriteLine($"    « {name.ReplaceLineEndings(" / ")} » en ({x}, {y})");
        }
    }
}
