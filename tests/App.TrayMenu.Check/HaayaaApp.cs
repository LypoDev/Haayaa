using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace Haayaa.TrayMenuCheck;

/// <summary>Haayaa lancé pour l'essai, avec ses propres données.</summary>
internal sealed class HaayaaApp : IDisposable
{
    private const uint TrayCallback = 0x8000 + 0x31; // NotifyIconNative.WM_TRAYCALLBACK

    private readonly Process _process;

    /// <summary>Lance Haayaa, avec le dock si ses réglages sont donnés.</summary>
    public HaayaaApp(string exe, object? dock = null, string[]? arguments = null)
    {
        Directory.CreateDirectory(Path.Combine(Data, "roaming"));
        File.WriteAllText(Path.Combine(Data, "roaming", "settings.json"),
            JsonSerializer.Serialize(new { version = 3, firstRunCompleted = true, dock = dock ?? new { enabled = false } }));
        var engines = CountEngines();
        _process = Process.Start(new ProcessStartInfo(Path.GetFullPath(exe), ["--data-dir", Data, .. arguments ?? []]))!;
        WaitUntilReady(engines, withDock: dock is not null);
    }

    public int Id => _process.Id;

    /// <summary>Dossier de données de l'essai.</summary>
    public string Data { get; } = Path.Combine(Path.GetTempPath(), "haayaa-essai-menu");

    /// <summary>Lignes du journal, que Haayaa est en train d'écrire.</summary>
    public IEnumerable<string> Log
    {
        get
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(Data, "local", "logs"), "*.log"))
            {
                using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                while (reader.ReadLine() is { } line)
                {
                    yield return line;
                }
            }
        }
    }

    /// <summary>Menu ou panneau ouvert, seule fenêtre volante sans titre de cette taille (zéro sinon).</summary>
    public IntPtr Menu => Native.VisibleWindows().FirstOrDefault(h => Native.PidOf(h) == Id && Native.IsPopup(h) &&
        Native.TitleOf(h).Length == 0 && Native.GetWindowRect(h, out var r) && r is { Width: > 100, Height: > 100 } && r.Left < Native.GetSystemMetrics(0));

    /// <summary>Fenêtre du dock (zéro s'il n'est pas affiché).</summary>
    public IntPtr Dock => Native.VisibleWindows().FirstOrDefault(h => Native.PidOf(h) == Id && Native.TitleOf(h) == "Haayaa — Dock");

    /// <summary>Fenêtre des réglages (zéro si elle est fermée).</summary>
    public IntPtr SettingsWindow => Native.VisibleWindows().FirstOrDefault(h => Native.PidOf(h) == Id && Native.TitleOf(h).StartsWith("Réglages", StringComparison.Ordinal));

    /// <summary>Autre fenêtre de Haayaa, par son titre (zéro si elle est fermée).</summary>
    public IntPtr Window(string title) => Native.VisibleWindows().FirstOrDefault(h => Native.PidOf(h) == Id && Native.TitleOf(h) == title);

    /// <summary>Demande le menu sans passer par la barre des tâches, comme le ferait l'Explorateur.</summary>
    public void RequestMenu() =>
        Native.PostMessage(Native.FindWindow("Haayaa.MessageWindow", null), TrayCallback, IntPtr.Zero, new IntPtr(Native.WM_CONTEXTMENU));

    /// <summary>
    /// Place l'icône directement dans la barre des tâches, ou dans les icônes cachées (réglage de Windows). À faire quand
    /// Haayaa est fermé : pris en compte à son prochain démarrage.
    /// </summary>
    public static bool Promote(string exe, bool promoted)
    {
        using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
        var found = false;
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            using var key = root!.OpenSubKey(name, writable: true);
            if (key?.GetValue("ExecutablePath") is string path && path.EndsWith(Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue("IsPromoted", promoted ? 1 : 0, RegistryValueKind.DWord);
                found = true;
            }
        }

        return found;
    }

    /// <summary>
    /// Attend la fin du démarrage, long sur une machine neuve : icône inscrite, moteurs des widgets tous lancés, dock
    /// affiché s'il est demandé (il arrive jusqu'à dix secondes après le reste), et deux secondes sans travail.
    /// </summary>
    private void WaitUntilReady(int enginesBefore, bool withDock)
    {
        var wait = Stopwatch.StartNew();
        var calm = 0;
        while (calm < 2 && wait.Elapsed < TimeSpan.FromSeconds(40))
        {
            var before = _process.TotalProcessorTime;
            var engines = CountEngines();
            Thread.Sleep(1000);
            _process.Refresh();
            if (_process.HasExited)
            {
                throw new InvalidOperationException($"Haayaa s'est fermé au démarrage (code {_process.ExitCode})");
            }

            var busy = Native.FindWindow("Haayaa.MessageWindow", null) == IntPtr.Zero ||
                       (withDock && Dock == IntPtr.Zero) ||
                       engines <= enginesBefore || engines != CountEngines() ||
                       _process.TotalProcessorTime - before > TimeSpan.FromMilliseconds(150);
            calm = busy ? 0 : calm + 1;
        }

        Console.WriteLine($"Haayaa prêt en {wait.Elapsed.TotalSeconds:F0} s{(calm < 2 ? " (encore occupé)" : string.Empty)}");
    }

    private static int CountEngines() => Process.GetProcessesByName("msedgewebview2").Length;

    public void Dispose()
    {
        // Fermeture normale (message du programme de désinstallation) : l'icône est retirée.
        Native.PostMessage(Native.FindWindow("Haayaa.MessageWindow", null), Native.RegisterWindowMessage("Haayaa.QuitInstance"), IntPtr.Zero, IntPtr.Zero);
        if (!_process.WaitForExit(10000))
        {
            Console.WriteLine("Haayaa ne s'est pas fermé : arrêt forcé");
            _process.Kill(entireProcessTree: true);
        }

        _process.Dispose();
        Thread.Sleep(1000);
    }
}
