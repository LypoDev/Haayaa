using System.Text;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Desktop;

/// <summary>Outils de diagnostic : arbre des fenêtres du bureau (utile pour comprendre une structure inattendue).</summary>
public static class DesktopDiagnostics
{
    /// <summary>Décrit Progman, ses enfants et les WorkerW de premier niveau.</summary>
    public static string DescribeTree(int maxDepth = 3)
    {
        var sb = new StringBuilder();
        var progman = User32.FindWindow("Progman", null);
        sb.AppendLine("Arbre du bureau :");
        if (progman == IntPtr.Zero)
        {
            sb.AppendLine("  (Progman introuvable)");
        }
        else
        {
            AppendWindow(sb, progman, 1);
            AppendChildren(sb, progman, 2, maxDepth);
        }

        var index = 0;
        User32.EnumWindows((top, _) =>
        {
            index++;
            var cls = User32.GetClassNameOf(top);
            if (cls == "WorkerW")
            {
                sb.Append("  [z=").Append(index).Append("] ");
                AppendWindow(sb, top, 0);
                AppendChildren(sb, top, 2, maxDepth);
            }

            return true;
        }, IntPtr.Zero);

        return sb.ToString();
    }

    private static void AppendChildren(StringBuilder sb, IntPtr parent, int depth, int maxDepth)
    {
        if (depth > maxDepth)
        {
            return;
        }

        for (var child = User32.GetWindow(parent, Win32.GW_CHILD); child != IntPtr.Zero; child = User32.GetWindow(child, Win32.GW_HWNDNEXT))
        {
            AppendWindow(sb, child, depth);
            AppendChildren(sb, child, depth + 1, maxDepth);
        }
    }

    private static void AppendWindow(StringBuilder sb, IntPtr hwnd, int depth)
    {
        User32.GetWindowRect(hwnd, out var r);
        User32.GetWindowThreadProcessId(hwnd, out var pid);
        var ex = (long)User32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE);
        sb.Append(new string(' ', depth * 2))
          .Append("0x").Append(hwnd.ToString("X"))
          .Append(" \"").Append(User32.GetClassNameOf(hwnd)).Append('"')
          .Append(" titre=\"").Append(User32.GetWindowTitle(hwnd)).Append('"')
          .Append(" visible=").Append(User32.IsWindowVisible(hwnd))
          .Append(" rect=").Append(r)
          .Append(" pid=").Append(pid)
          .Append(" exStyle=0x").Append(ex.ToString("X"))
          .AppendLine();
    }
}
