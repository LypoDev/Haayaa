using System.Text.Json;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.IO;

namespace Haayaa.Core.Settings;

/// <summary>
/// Charge et enregistre les réglages. Les modifications passent par <see cref="Update"/> :
/// l'événement <see cref="Changed"/> est déclenché puis l'enregistrement est différé (regroupement).
/// </summary>
public sealed class SettingsStore : IDisposable
{
    private readonly string _path;
    private readonly DebouncedAction _save;
    private readonly object _lock = new();

    private SettingsStore(string path, AppSettings settings)
    {
        _path = path;
        Current = settings;
        _save = new DebouncedAction(TimeSpan.FromMilliseconds(400), SaveNow);
    }

    public AppSettings Current { get; }

    /// <summary>Les réglages ont changé (appelé sur le thread de l'appelant de <see cref="Update"/>).</summary>
    public event Action<AppSettings>? Changed;

    public static SettingsStore Load(string path)
    {
        AppSettings? settings = null;
        var text = AtomicFile.ReadAllTextOrNull(path);
        if (text is not null)
        {
            try
            {
                settings = JsonSerializer.Deserialize<AppSettings>(text, JsonDefaults.Files);
            }
            catch (JsonException ex)
            {
                Log.Warn($"[réglages] fichier illisible, valeurs par défaut utilisées ({ex.Message})");
                TryBackupCorrupted(path);
            }
        }

        settings ??= new AppSettings();
        var fromVersion = settings.Version;
        var migrated = settings.Migrate();
        settings.Normalize();
        var store = new SettingsStore(path, settings);
        if (migrated)
        {
            Log.Info($"[réglages] mis à niveau de la version {fromVersion} à la version {settings.Version}");
            store.SaveNow();
        }

        return store;
    }

    /// <summary>Modifie les réglages, notifie les abonnés et programme l'enregistrement.</summary>
    public void Update(Action<AppSettings> mutate)
    {
        lock (_lock)
        {
            mutate(Current);
            Current.Normalize();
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
            Log.Error("[réglages] enregistrement impossible", ex);
        }
    }

    internal static void TryBackupCorrupted(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Copy(path, path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss"), overwrite: true);
            }
        }
        catch (Exception)
        {
            // Pas critique.
        }
    }

    public void Dispose()
    {
        _save.Flush();
        _save.Dispose();
    }
}
