using System.Text.Json;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.IO;

namespace Haayaa.Core.Launcher;

/// <summary>
/// Charge et enregistre l'accueil du lanceur (launcher.json). Comme pour les réglages, les modifications passent
/// par <see cref="Update"/> : l'événement <see cref="Changed"/> est déclenché, puis l'enregistrement est différé.
/// </summary>
public sealed class LauncherStore : IDisposable
{
    private readonly string _path;
    private readonly DebouncedAction _save;
    private readonly object _lock = new();

    private LauncherStore(string path, LauncherLayout layout, bool isNew)
    {
        _path = path;
        Current = layout;
        IsNew = isNew;
        _save = new DebouncedAction(TimeSpan.FromMilliseconds(400), SaveNow);
    }

    public LauncherLayout Current { get; }

    /// <summary>Vrai tant qu'aucun accueil n'a été enregistré (premier lancement) : l'accueil par défaut reste à composer.</summary>
    public bool IsNew { get; private set; }

    /// <summary>L'accueil a changé (thread de l'appelant de <see cref="Update"/>).</summary>
    public event Action<LauncherLayout>? Changed;

    public static LauncherStore Load(string path)
    {
        LauncherLayout? layout = null;
        var text = AtomicFile.ReadAllTextOrNull(path);
        if (text is not null)
        {
            try
            {
                layout = JsonSerializer.Deserialize<LauncherLayout>(text, JsonDefaults.Files);
            }
            catch (JsonException ex)
            {
                Log.Warn($"[lanceur] fichier illisible, accueil par défaut ({ex.Message})");
                BackupCorrupted(path);
            }
        }

        var isNew = layout is null;
        layout ??= new LauncherLayout();
        layout.Normalize();
        return new LauncherStore(path, layout, isNew);
    }

    /// <summary>Modifie l'accueil, notifie les abonnés et programme l'enregistrement.</summary>
    public void Update(Action<LauncherLayout> mutate)
    {
        lock (_lock)
        {
            mutate(Current);
            Current.Normalize();
            IsNew = false;
        }

        Changed?.Invoke(Current);
        _save.Trigger();
    }

    public void SaveNow()
    {
        try
        {
            string json;
            lock (_lock)
            {
                json = JsonSerializer.Serialize(Current, JsonDefaults.Files);
            }

            AtomicFile.WriteAllText(_path, json);
        }
        catch (Exception ex)
        {
            Log.Error("[lanceur] enregistrement impossible", ex);
        }
    }

    public void Dispose()
    {
        _save.Flush();
        _save.Dispose();
    }

    private static void BackupCorrupted(string path)
    {
        try
        {
            File.Copy(path, path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss"), overwrite: true);
        }
        catch (Exception)
        {
            // Pas critique.
        }
    }
}
