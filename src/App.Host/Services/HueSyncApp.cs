using System.ComponentModel;
using System.Diagnostics;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Hue;
using Haayaa.Host.Dock;
using Haayaa.Native.Interop;
using Haayaa.Native.Taskbar;
using Haayaa.Native.Windows;
using Microsoft.Win32;

namespace Haayaa.Host.Services;

/// <summary>L'application Philips Hue Sync installée sur l'ordinateur : présence et ouverture.</summary>
internal static class HueSyncApp
{
    private const string ProcessName = "HueSync";

    /// <summary>Temps laissé à Hue Sync, après son lancement, pour accepter les commandes.</summary>
    private static readonly TimeSpan s_startupTime = TimeSpan.FromSeconds(12);

    /// <summary>Dossier d'installation inscrit dans Windows (recherché une seule fois : la liste des programmes est longue).</summary>
    private static readonly Lazy<string?> s_registeredFolder = new(FindRegisteredFolder);

    public static HueSyncPresence GetPresence()
    {
        var processes = Process.GetProcessesByName(ProcessName);
        try
        {
            if (processes.Length == 0)
            {
                return FindFolder() is null ? HueSyncPresence.Missing : HueSyncPresence.Closed;
            }

            return processes.All(IsStarting) ? HueSyncPresence.Starting : HueSyncPresence.Running;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    /// <summary>Affiche Hue Sync : sa fenêtre si elle est ouverte, sinon comme le fait son raccourci du menu Démarrer.</summary>
    public static void Open()
    {
        var window = TaskbarWindows.Enumerate().FirstOrDefault(IsHueSyncWindow);
        if (window != IntPtr.Zero)
        {
            TaskbarWindows.Activate(window);
            Foreground.Take(window);
            return;
        }

        if (FindFolder() is { } folder)
        {
            var starter = Path.Combine(folder, "HueSyncStarter.exe");
            Log.Info("[hue] ouverture de Hue Sync");
            DockApps.Launch(File.Exists(starter) ? starter : Path.Combine(folder, ProcessName + ".exe"),
                File.Exists(starter) ? "-normal" : null);
        }
    }

    private static bool IsStarting(Process process)
    {
        try
        {
            return DateTime.Now - process.StartTime < s_startupTime;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false; // heure de lancement refusée ou processus terminé
        }
    }

    private static bool IsHueSyncWindow(IntPtr hwnd)
    {
        User32.GetWindowThreadProcessId(hwnd, out var pid);
        return string.Equals(Path.GetFileNameWithoutExtension(Kernel32.GetProcessImagePath(pid)), ProcessName, StringComparison.OrdinalIgnoreCase);
    }

    private static string? FindFolder()
    {
        var usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Hue Sync");
        return Contains(usual) ? usual : Contains(s_registeredFolder.Value) ? s_registeredFolder.Value : null;
    }

    private static bool Contains(string? folder) => folder is not null && File.Exists(Path.Combine(folder, ProcessName + ".exe"));

    private static string? FindRegisteredFolder()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var programs = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var name in programs?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var program = programs!.OpenSubKey(name);
                if (program?.GetValue("DisplayName") as string == "Hue Sync")
                {
                    return program.GetValue("InstallLocation") as string;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Log.Warn("[hue] recherche de Hue Sync impossible", ex);
        }

        return null;
    }
}
