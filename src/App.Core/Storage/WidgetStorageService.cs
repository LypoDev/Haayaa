using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haayaa.Core.Bridge;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.IO;
using Haayaa.Core.Layout;

namespace Haayaa.Core.Storage;

/// <summary>
/// Stockage clé/valeur propre à chaque instance de widget (permission « storage ») :
/// un fichier JSON par instance dans %APPDATA%\Haayaa\storage, quota de 5 Mo, enregistrement différé.
/// </summary>
public sealed class WidgetStorageService : IDisposable
{
    public const long QuotaBytes = 5 * 1024 * 1024;
    public const int MaxKeyLength = 256;

    private readonly string _dir;
    private readonly Dictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private readonly object _lock = new();
    private readonly DebouncedAction _save;

    public WidgetStorageService(string dir)
    {
        _dir = dir;
        Directory.CreateDirectory(dir);
        _save = new DebouncedAction(TimeSpan.FromMilliseconds(500), SaveDirty);
    }

    private sealed class Bucket
    {
        public required Dictionary<string, JsonNode?> Values { get; init; }

        public long Size { get; set; }

        public bool Dirty { get; set; }
    }

    public JsonNode? Get(string instanceId, string key)
    {
        lock (_lock)
        {
            return GetBucket(instanceId).Values.TryGetValue(key, out var v) ? v?.DeepClone() : null;
        }
    }

    public void Set(string instanceId, string key, JsonNode? value)
    {
        ValidateKey(key);
        lock (_lock)
        {
            var bucket = GetBucket(instanceId);
            var oldSize = bucket.Values.TryGetValue(key, out var old) ? EntrySize(key, old) : 0;
            var newSize = EntrySize(key, value);
            if (bucket.Size - oldSize + newSize > QuotaBytes)
            {
                throw new BridgeException(BridgeErrors.QuotaExceeded,
                    $"Quota de stockage dépassé ({QuotaBytes / (1024 * 1024)} Mo par widget).");
            }

            bucket.Values[key] = value?.DeepClone();
            bucket.Size += newSize - oldSize;
            bucket.Dirty = true;
        }

        _save.Trigger();
    }

    public bool Remove(string instanceId, string key)
    {
        bool removed;
        lock (_lock)
        {
            var bucket = GetBucket(instanceId);
            removed = bucket.Values.Remove(key, out var old);
            if (removed)
            {
                bucket.Size -= EntrySize(key, old);
                bucket.Dirty = true;
            }
        }

        if (removed)
        {
            _save.Trigger();
        }

        return removed;
    }

    public IReadOnlyList<string> Keys(string instanceId)
    {
        lock (_lock)
        {
            return GetBucket(instanceId).Values.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        }
    }

    public JsonObject GetAll(string instanceId)
    {
        lock (_lock)
        {
            var result = new JsonObject();
            foreach (var (k, v) in GetBucket(instanceId).Values)
            {
                result[k] = v?.DeepClone();
            }

            return result;
        }
    }

    public long GetUsage(string instanceId)
    {
        lock (_lock)
        {
            return GetBucket(instanceId).Size;
        }
    }

    public void Clear(string instanceId)
    {
        lock (_lock)
        {
            var bucket = GetBucket(instanceId);
            bucket.Values.Clear();
            bucket.Size = 0;
            bucket.Dirty = true;
        }

        _save.Trigger();
    }

    /// <summary>Supprime définitivement les données d'une instance (widget retiré).</summary>
    public void Delete(string instanceId)
    {
        if (!LayoutStore.IsValidInstanceId(instanceId))
        {
            return;
        }

        lock (_lock)
        {
            _buckets.Remove(instanceId);
            try
            {
                var file = FileFor(instanceId);
                if (File.Exists(file))
                {
                    File.Delete(file);
                }

                if (File.Exists(file + ".bak"))
                {
                    File.Delete(file + ".bak");
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"[stockage] suppression impossible pour {instanceId}", ex);
            }
        }
    }

    /// <summary>Instances ayant des données sur le disque.</summary>
    public IReadOnlyList<string> ListStoredInstances()
    {
        try
        {
            return Directory.EnumerateFiles(_dir, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>().ToList();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    public void Flush() => _save.Flush();

    private Bucket GetBucket(string instanceId)
    {
        if (!LayoutStore.IsValidInstanceId(instanceId))
        {
            throw new BridgeException(BridgeErrors.InvalidRequest, "Identifiant d'instance invalide.");
        }

        if (_buckets.TryGetValue(instanceId, out var bucket))
        {
            return bucket;
        }

        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        var text = AtomicFile.ReadAllTextOrNull(FileFor(instanceId));
        if (text is not null)
        {
            try
            {
                if (JsonNode.Parse(text) is JsonObject obj)
                {
                    foreach (var (k, v) in obj)
                    {
                        values[k] = v?.DeepClone();
                    }
                }
            }
            catch (JsonException ex)
            {
                Log.Warn($"[stockage] données illisibles pour {instanceId} : {ex.Message}");
            }
        }

        bucket = new Bucket { Values = values, Size = values.Sum(kv => EntrySize(kv.Key, kv.Value)) };
        _buckets[instanceId] = bucket;
        return bucket;
    }

    private void SaveDirty()
    {
        List<(string File, string Json)> toWrite = new();
        lock (_lock)
        {
            foreach (var (id, bucket) in _buckets)
            {
                if (!bucket.Dirty)
                {
                    continue;
                }

                var obj = new JsonObject();
                foreach (var (k, v) in bucket.Values)
                {
                    obj[k] = v?.DeepClone();
                }

                toWrite.Add((FileFor(id), obj.ToJsonString(JsonDefaults.Files)));
                bucket.Dirty = false;
            }
        }

        foreach (var (file, json) in toWrite)
        {
            try
            {
                AtomicFile.WriteAllText(file, json);
            }
            catch (Exception ex)
            {
                Log.Error($"[stockage] écriture impossible : {file}", ex);
            }
        }
    }

    private string FileFor(string instanceId) => Path.Combine(_dir, instanceId + ".json");

    private static long EntrySize(string key, JsonNode? value) =>
        Encoding.UTF8.GetByteCount(key) + (value is null ? 4 : Encoding.UTF8.GetByteCount(value.ToJsonString())) + 8;

    private static void ValidateKey(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > MaxKeyLength)
        {
            throw new BridgeException(BridgeErrors.InvalidParams, $"Clé invalide (1 à {MaxKeyLength} caractères).");
        }
    }

    public void Dispose()
    {
        _save.Flush();
        _save.Dispose();
    }
}
