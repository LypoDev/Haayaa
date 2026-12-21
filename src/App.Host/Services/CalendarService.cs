using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows.Threading;
using Haayaa.Core;
using Haayaa.Core.Calendars;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.IO;
using Haayaa.Core.Settings;

namespace Haayaa.Host.Services;

/// <summary>Erreur compréhensible par l'utilisateur (ajout ou actualisation d'un agenda).</summary>
public sealed class CalendarException(string message) : Exception(message);

/// <summary>État d'un agenda, affiché dans Réglages › Agendas.</summary>
public sealed record CalendarStatus(CalendarSource Source, int EventCount, DateTime? UpdatedAt, string? Error, bool Refreshing);

/// <summary>Occurrence transmise aux widgets (heures locales « 2026-12-24T18:30:00 », fin exclue).</summary>
public sealed record CalendarEventInfo(string Title, string? Location, string Start, string End, bool AllDay, string Calendar, string Color);

/// <summary>
/// Agendas iCalendar de l'utilisateur : fichiers .ics importés et abonnements (lien iCal de Google Agenda, Outlook…).
/// Haayaa les télécharge lui-même : les widgets ne voient que les événements, jamais les adresses (souvent secrètes),
/// et ne peuvent pas lui faire télécharger autre chose. Dernière version gardée en cache (affichage hors ligne),
/// actualisée peu après le démarrage puis toutes les heures. Toutes les méthodes s'appellent depuis le fil de l'interface.
/// </summary>
public sealed class CalendarService : IDisposable
{
    /// <summary>Taille maximale d'un agenda (fichier ou téléchargement).</summary>
    public const int MaxBytes = 20 * 1024 * 1024;

    private static readonly TimeSpan FirstRefreshDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(60);

    private static readonly string[] s_palette =
    {
        "#4F8CFF", "#E5484D", "#30A46C", "#F5A524", "#8E4EC6", "#12A594", "#E54D9E", "#978365",
    };

    private static readonly Lazy<HttpClient> s_http = new(CreateHttpClient);

    private readonly SettingsStore _settings;
    private readonly AppPaths _paths;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _timer;
    private bool _disposed;

    private sealed class Entry
    {
        public IcsCalendar? Calendar { get; set; }

        public DateTime? UpdatedAt { get; set; }

        public string? Error { get; set; }

        public bool Refreshing { get; set; }
    }

    public CalendarService(SettingsStore settings, AppPaths paths)
    {
        _settings = settings;
        _paths = paths;
        _timer = new DispatcherTimer { Interval = FirstRefreshDelay };
        _timer.Tick += OnTimer;
    }

    /// <summary>Agendas ajoutés ou retirés, événements actualisés (fil de l'interface).</summary>
    public event Action? Changed;

    /// <summary>Agendas, dans l'ordre d'ajout.</summary>
    public IReadOnlyList<CalendarSource> Sources => _settings.Current.Calendars.Sources.ToList();

    /// <summary>État de chaque agenda.</summary>
    public IReadOnlyList<CalendarStatus> Statuses => Sources
        .Select(s =>
        {
            _entries.TryGetValue(s.Id, out var e);
            return new CalendarStatus(s, e?.Calendar?.Events.Count ?? 0, e?.UpdatedAt, e?.Error, e?.Refreshing ?? false);
        })
        .ToList();

    /// <summary>Charge les agendas enregistrés (fichiers et caches), puis programme les actualisations.</summary>
    public async Task StartAsync()
    {
        foreach (var source in Sources)
        {
            var path = source.Url is null ? ImportedPath(source.Id) : CachePath(source.Id);
            var entry = EntryOf(source.Id);
            try
            {
                var loaded = await Task.Run<(IcsCalendar Calendar, DateTime Time)?>(() =>
                    File.Exists(path) ? (IcsParser.Parse(File.ReadAllText(path, Encoding.UTF8)), File.GetLastWriteTime(path)) : null);
                if (loaded is { } l)
                {
                    entry.Calendar = l.Calendar;
                    entry.UpdatedAt = l.Time;
                }
                else if (source.Url is null)
                {
                    entry.Error = "Fichier de l'agenda introuvable : retirez-le puis importez-le de nouveau.";
                }
            }
            catch (Exception ex)
            {
                // Un agenda illisible ne doit empêcher ni les autres ni les actualisations.
                entry.Error = "Lecture impossible : " + ex.Message;
                Log.Warn($"[agendas] {source.Id} : lecture impossible", ex);
            }
        }

        var subscriptions = Sources.Count(s => s.Url is not null);
        Log.Info($"[agendas] {Sources.Count} agenda(s), dont {subscriptions} abonnement(s)");
        if (!_disposed)
        {
            _timer.Start();
        }

        RaiseChanged();
    }

    /// <summary>Ajoute un abonnement : télécharge l'agenda (erreur compréhensible sinon) et l'enregistre.</summary>
    public async Task<CalendarSource> SubscribeAsync(string address)
    {
        var url = CalendarAddress.Normalize(address)
                  ?? throw new CalendarException("Adresse invalide : collez le lien iCal de l'agenda (il commence par https:// ou webcal://).");
        CheckRoom();
        if (Sources.Any(s => string.Equals(s.Url, url, StringComparison.Ordinal)))
        {
            throw new CalendarException("Cet agenda est déjà dans la liste.");
        }

        var text = await DownloadAsync(url);
        var calendar = await Task.Run(() => ParseOrThrow(text));
        var source = new CalendarSource
        {
            Id = NewId(),
            Name = calendar.Name ?? CalendarAddress.Host(url),
            Url = url,
            Color = NextColor(),
        };
        await Task.Run(() => WriteFile(CachePath(source.Id), text));
        Add(source, calendar);
        Log.Info($"[agendas] abonnement {source.Id} ajouté ({CalendarAddress.Host(url)}, {calendar.Events.Count} événements)");
        return source;
    }

    /// <summary>Importe un fichier .ics : copié dans le dossier des agendas (le fichier d'origine peut être supprimé).</summary>
    public async Task<CalendarSource> ImportAsync(string filePath)
    {
        CheckRoom();
        var info = new FileInfo(filePath);
        if (!info.Exists)
        {
            throw new CalendarException("Fichier introuvable.");
        }

        if (info.Length > MaxBytes)
        {
            throw new CalendarException("Fichier trop volumineux (20 Mo au plus).");
        }

        var text = await Task.Run(() => Decode(File.ReadAllBytes(filePath)));
        var calendar = await Task.Run(() => ParseOrThrow(text));
        var source = new CalendarSource
        {
            Id = NewId(),
            Name = calendar.Name ?? Path.GetFileNameWithoutExtension(filePath),
            Color = NextColor(),
        };
        await Task.Run(() => WriteFile(ImportedPath(source.Id), text));
        Add(source, calendar);
        Log.Info($"[agendas] fichier importé dans l'agenda {source.Id} ({calendar.Events.Count} événements)");
        return source;
    }

    /// <summary>Retire un agenda et supprime sa copie locale.</summary>
    public void Remove(string id)
    {
        if (!CalendarSource.IsValidId(id))
        {
            return;
        }

        _settings.Update(s => s.Calendars.Sources.RemoveAll(x => x.Id == id));
        _entries.Remove(id);
        foreach (var path in new[] { CachePath(id), ImportedPath(id) })
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"[agendas] {id} : suppression du fichier impossible", ex);
            }
        }

        Log.Info($"[agendas] agenda {id} retiré");
        RaiseChanged();
    }

    /// <summary>Modifie le nom, la couleur ou la visibilité d'un agenda.</summary>
    public void Update(string id, Action<CalendarSource> change)
    {
        _settings.Update(s =>
        {
            if (s.Calendars.Sources.FirstOrDefault(x => x.Id == id) is { } source)
            {
                change(source);
            }
        });
        RaiseChanged();
    }

    /// <summary>Couleur suivante de la palette pour un agenda (pour la changer d'un clic).</summary>
    public static string NextColorAfter(string color)
    {
        var i = Array.FindIndex(s_palette, c => c.Equals(color, StringComparison.OrdinalIgnoreCase));
        return s_palette[(i + 1) % s_palette.Length];
    }

    /// <summary>Actualise les abonnements (tous, ou un seul) ; un fichier importé est relu.</summary>
    public async Task RefreshAsync(string? id = null)
    {
        foreach (var source in Sources.Where(s => id is null || s.Id == id))
        {
            if (source.Url is null)
            {
                if (id is not null)
                {
                    await ReloadImportedAsync(source);
                }

                continue;
            }

            await RefreshSubscriptionAsync(source);
        }
    }

    /// <summary>Occurrences des agendas visibles entre deux heures locales (fin exclue), triées.</summary>
    public async Task<List<CalendarEventInfo>> GetEventsAsync(DateTime from, DateTime to)
    {
        var visible = Sources
            .Where(s => s.Visible && _entries.TryGetValue(s.Id, out var e) && e.Calendar is not null)
            .Select(s => (Source: s, Calendar: _entries[s.Id].Calendar!))
            .ToList();
        if (visible.Count == 0)
        {
            return new List<CalendarEventInfo>();
        }

        return await Task.Run(() =>
        {
            var local = TimeZoneInfo.Local;
            var all = new List<(CalendarOccurrence Occurrence, CalendarSource Source)>();
            foreach (var (source, calendar) in visible)
            {
                all.AddRange(CalendarExpander.Expand(calendar, from, to, local).Select(o => (o, source)));
            }

            return all
                .OrderBy(x => x.Occurrence.Start)
                .ThenByDescending(x => x.Occurrence.AllDay)
                .Take(CalendarExpander.MaxOccurrences)
                .Select(x => new CalendarEventInfo(
                    string.IsNullOrWhiteSpace(x.Occurrence.Title) ? "Sans titre" : x.Occurrence.Title,
                    x.Occurrence.Location,
                    Format(x.Occurrence.Start),
                    Format(x.Occurrence.End),
                    x.Occurrence.AllDay,
                    x.Source.Id,
                    x.Source.Color))
                .ToList();
        });
    }

    /// <summary>Agendas tels que les widgets les voient : ni adresse ni chemin.</summary>
    public object ListForWidgets() => Statuses
        .Select(s => new
        {
            id = s.Source.Id,
            name = s.Source.Name,
            color = s.Source.Color,
            visible = s.Source.Visible,
            events = s.EventCount,
            updated = s.UpdatedAt is { } u ? Format(u) : null,
            error = s.Error is not null,
        })
        .ToList();

    // ------------------------------------------------------------------ Actualisation

    private async void OnTimer(object? sender, EventArgs e)
    {
        _timer.Interval = RefreshInterval;
        try
        {
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Warn("[agendas] actualisation automatique impossible", ex);
        }
    }

    private async Task RefreshSubscriptionAsync(CalendarSource source)
    {
        var entry = EntryOf(source.Id);
        if (entry.Refreshing || source.Url is null)
        {
            return;
        }

        entry.Refreshing = true;
        RaiseChanged();
        try
        {
            var text = await DownloadAsync(source.Url);
            var calendar = await Task.Run(() => ParseOrThrow(text));
            if (!Sources.Any(s => s.Id == source.Id))
            {
                return; // retiré pendant le téléchargement : rien à enregistrer
            }

            await Task.Run(() => WriteFile(CachePath(source.Id), text));
            entry.Calendar = calendar;
            entry.UpdatedAt = DateTime.Now;
            entry.Error = null;
            Log.Info($"[agendas] {source.Id} actualisé ({CalendarAddress.Host(source.Url)}, {calendar.Events.Count} événements)");
        }
        catch (Exception ex) when (ex is CalendarException or HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            entry.Error = Describe(ex);
            Log.Warn($"[agendas] {source.Id} : actualisation impossible ({CalendarAddress.Host(source.Url)}) : {entry.Error}");
        }
        finally
        {
            entry.Refreshing = false;
            if (!_disposed)
            {
                RaiseChanged();
            }
        }
    }

    private async Task ReloadImportedAsync(CalendarSource source)
    {
        var entry = EntryOf(source.Id);
        try
        {
            var path = ImportedPath(source.Id);
            var calendar = await Task.Run(() => ParseOrThrow(File.ReadAllText(path, Encoding.UTF8)));
            entry.Calendar = calendar;
            entry.UpdatedAt = File.GetLastWriteTime(path);
            entry.Error = null;
        }
        catch (Exception ex) when (ex is CalendarException or IOException or UnauthorizedAccessException)
        {
            entry.Error = Describe(ex);
        }

        RaiseChanged();
    }

    private static async Task<string> DownloadAsync(string url)
    {
        using var cts = new CancellationTokenSource(DownloadTimeout);
        using var response = await s_http.Value.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if (!response.IsSuccessStatusCode)
        {
            throw new CalendarException(response.StatusCode switch
            {
                HttpStatusCode.NotFound or HttpStatusCode.Gone =>
                    "Agenda introuvable (le lien a peut-être été réinitialisé) : copiez de nouveau son lien iCal.",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    "Accès refusé : ce lien n'est pas l'adresse iCal (publique ou secrète) de l'agenda.",
                _ => $"Le serveur de l'agenda a répondu par une erreur ({(int)response.StatusCode}). Nouvel essai plus tard.",
            });
        }

        if (response.Content.Headers.ContentLength is > MaxBytes)
        {
            throw new CalendarException("Agenda trop volumineux (20 Mo au plus).");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cts.Token)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBytes)
            {
                throw new CalendarException("Agenda trop volumineux (20 Mo au plus).");
            }
        }

        return Decode(buffer.ToArray());
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            MaxAutomaticRedirections = 5,
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppInfo.Name}/{AppInfo.Version}");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/calendar");
        client.DefaultRequestHeaders.Accept.ParseAdd("*/*;q=0.5");
        return client;
    }

    // ------------------------------------------------------------------ Outils

    private static IcsCalendar ParseOrThrow(string text)
    {
        if (!CalendarAddress.LooksLikeICalendar(text))
        {
            throw new CalendarException(
                "Ce n'est pas un agenda au format iCal. Google Agenda : paramètres de l'agenda › « Adresse secrète au format iCal ». " +
                "Outlook : Paramètres › Calendrier › Calendriers partagés › Publier un calendrier › lien ICS.");
        }

        return IcsParser.Parse(text);
    }

    private static string Decode(byte[] bytes) => new UTF8Encoding(false).GetString(bytes).TrimStart('\uFEFF');

    private static string Describe(Exception ex) => ex switch
    {
        CalendarException => ex.Message,
        TaskCanceledException => "Le serveur de l'agenda ne répond pas. Nouvel essai plus tard.",
        HttpRequestException => "Connexion impossible au serveur de l'agenda. Nouvel essai plus tard.",
        _ => "Enregistrement impossible : " + ex.Message,
    };

    private static string Format(DateTime value) => value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    private void Add(CalendarSource source, IcsCalendar calendar)
    {
        _entries[source.Id] = new Entry { Calendar = calendar, UpdatedAt = DateTime.Now };
        _settings.Update(s => s.Calendars.Sources.Add(source));
        RaiseChanged();
    }

    private void CheckRoom()
    {
        if (Sources.Count >= CalendarSettings.MaxSources)
        {
            throw new CalendarException($"{CalendarSettings.MaxSources} agendas au plus : retirez-en un d'abord.");
        }
    }

    private string NextColor()
    {
        var used = Sources.Select(s => s.Color).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return s_palette.FirstOrDefault(c => !used.Contains(c)) ?? s_palette[Sources.Count % s_palette.Length];
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];

    private Entry EntryOf(string id)
    {
        if (!_entries.TryGetValue(id, out var entry))
        {
            _entries[id] = entry = new Entry();
        }

        return entry;
    }

    // L'identifiant est vérifié (lettres minuscules et chiffres) : il ne peut pas sortir du dossier.
    private string ImportedPath(string id) => Path.Combine(_paths.CalendarsDir, id + ".ics");

    private string CachePath(string id) => Path.Combine(_paths.CalendarCacheDir, id + ".ics");

    private static void WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.WriteAllText(path, text);
    }

    private void RaiseChanged() => Changed?.Invoke();

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTimer;
    }
}
