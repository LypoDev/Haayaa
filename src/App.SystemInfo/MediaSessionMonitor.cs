using Haayaa.Core.Diagnostics;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Haayaa.SystemInfo;

/// <summary>État de la session multimédia en cours (toutes applications : Spotify, navigateur, Lecteur multimédia…).</summary>
/// <param name="Status">playing | paused | stopped | changing | opened | closed</param>
/// <param name="PositionSeconds">Position à l'instant <paramref name="UpdatedAt"/> (à extrapoler si « playing »).</param>
/// <param name="Thumbnail">Pochette (URL data:), si disponible.</param>
public sealed record MediaState(
    string? Title,
    string? Artist,
    string? Album,
    string? AppId,
    string? AppName,
    string Status,
    bool CanPlay,
    bool CanPause,
    bool CanNext,
    bool CanPrevious,
    double? PositionSeconds,
    double? DurationSeconds,
    long UpdatedAt,
    string? Thumbnail);

/// <summary>
/// Suit la session multimédia courante de Windows (GlobalSystemMediaTransportControlsSessionManager)
/// et permet de la contrôler. Les événements sont regroupés (150 ms) et déclenchés sur un thread du pool.
/// </summary>
public sealed class MediaSessionMonitor : IDisposable
{
    private const int MaxThumbnailBytes = 600 * 1024;

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private Timer? _debounce;
    private string? _thumbnailKey;
    private string? _thumbnail;
    private int _subscribers;
    private bool _started;
    private bool _disposed;

    /// <summary>État courant (null : aucune session).</summary>
    public MediaState? Current { get; private set; }

    /// <summary>L'état a changé (null : plus de session).</summary>
    public event Action<MediaState?>? Changed;

    /// <summary>Démarre le suivi au premier abonné.</summary>
    public async Task AddSubscriberAsync()
    {
        if (Interlocked.Increment(ref _subscribers) == 1)
        {
            await StartAsync().ConfigureAwait(false);
        }
    }

    public void RemoveSubscriber()
    {
        if (Interlocked.Decrement(ref _subscribers) <= 0)
        {
            Interlocked.Exchange(ref _subscribers, 0);
        }
    }

    public async Task StartAsync()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => AttachCurrentSession();
            _manager.SessionsChanged += (_, _) => AttachCurrentSession();
            _debounce = new Timer(_ => _ = RefreshAsync(), null, Timeout.Infinite, Timeout.Infinite);
            AttachCurrentSession();
            await RefreshAsync().ConfigureAwait(false);
            Log.Info("[média] suivi de la session multimédia démarré");
        }
        catch (Exception ex)
        {
            Log.Warn("[média] API Windows Media Session indisponible", ex);
        }
    }

    /// <summary>État immédiat (démarre le suivi si nécessaire).</summary>
    public async Task<MediaState?> GetAsync()
    {
        if (!_started)
        {
            await StartAsync().ConfigureAwait(false);
        }

        return Current;
    }

    /// <summary>Commande de lecture : playPause, play, pause, next, previous, stop.</summary>
    public async Task<bool> ControlAsync(string action)
    {
        if (!_started)
        {
            await StartAsync().ConfigureAwait(false);
        }

        var session = _session;
        if (session is null)
        {
            return false;
        }

        try
        {
            var ok = action switch
            {
                "playPause" => await session.TryTogglePlayPauseAsync(),
                "play" => await session.TryPlayAsync(),
                "pause" => await session.TryPauseAsync(),
                "next" => await session.TrySkipNextAsync(),
                "previous" => await session.TrySkipPreviousAsync(),
                "stop" => await session.TryStopAsync(),
                _ => throw new ArgumentException("Action inconnue : " + action),
            };
            ScheduleRefresh();
            return ok;
        }
        catch (ArgumentException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"[média] commande « {action} » impossible", ex);
            return false;
        }
    }

    private void AttachCurrentSession()
    {
        if (_disposed || _manager is null)
        {
            return;
        }

        GlobalSystemMediaTransportControlsSession? session;
        try
        {
            session = _manager.GetCurrentSession();
        }
        catch (Exception)
        {
            session = null;
        }

        if (!ReferenceEquals(session, _session))
        {
            if (_session is not null)
            {
                try
                {
                    _session.MediaPropertiesChanged -= OnSessionChanged;
                    _session.PlaybackInfoChanged -= OnSessionChanged;
                    _session.TimelinePropertiesChanged -= OnSessionChanged;
                }
                catch (Exception)
                {
                }
            }

            _session = session;
            if (session is not null)
            {
                session.MediaPropertiesChanged += OnSessionChanged;
                session.PlaybackInfoChanged += OnSessionChanged;
                session.TimelinePropertiesChanged += OnSessionChanged;
            }
        }

        ScheduleRefresh();
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession sender, object args) => ScheduleRefresh();

    private void ScheduleRefresh() => _debounce?.Change(150, Timeout.Infinite);

    private async Task RefreshAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _refreshLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var state = await ReadStateAsync().ConfigureAwait(false);
            if (!Equals(state, Current))
            {
                Current = state;
                Changed?.Invoke(state);
            }
        }
        catch (Exception ex)
        {
            Log.Debug("[média] lecture de l'état : " + ex.Message);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task<MediaState?> ReadStateAsync()
    {
        var session = _session;
        if (session is null)
        {
            return null;
        }

        GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
        try
        {
            props = await session.TryGetMediaPropertiesAsync();
        }
        catch (Exception)
        {
            // Certaines applications refusent momentanément (changement de piste).
        }

        var playback = session.GetPlaybackInfo();
        var controls = playback?.Controls;
        var timeline = session.GetTimelineProperties();
        var status = playback?.PlaybackStatus switch
        {
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => "playing",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => "paused",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => "stopped",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing => "changing",
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened => "opened",
            _ => "closed",
        };

        double? duration = null, position = null;
        long updatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (timeline is not null)
        {
            var total = (timeline.EndTime - timeline.StartTime).TotalSeconds;
            if (total > 0.5)
            {
                duration = Math.Round(total, 1);
                position = Math.Round(Math.Clamp((timeline.Position - timeline.StartTime).TotalSeconds, 0, total), 1);
                if (timeline.LastUpdatedTime.Year > 2000)
                {
                    updatedAt = timeline.LastUpdatedTime.ToUnixTimeMilliseconds();
                }
            }
        }

        var title = Clean(props?.Title);
        var artist = Clean(props?.Artist) ?? Clean(props?.AlbumArtist);
        var album = Clean(props?.AlbumTitle);
        var appId = session.SourceAppUserModelId;

        // Pochette : relue seulement quand le morceau change.
        var key = $"{appId}|{title}|{artist}|{album}";
        if (key != _thumbnailKey)
        {
            _thumbnailKey = key;
            _thumbnail = props?.Thumbnail is { } thumb ? await ReadThumbnailAsync(thumb).ConfigureAwait(false) : null;
        }

        return new MediaState(title, artist, album, appId, FriendlyAppName(appId), status,
            controls?.IsPlayEnabled ?? false, controls?.IsPauseEnabled ?? false,
            controls?.IsNextEnabled ?? false, controls?.IsPreviousEnabled ?? false,
            position, duration, updatedAt, _thumbnail);
    }

    private static async Task<string?> ReadThumbnailAsync(IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync();
            if (stream.Size == 0 || stream.Size > MaxThumbnailBytes)
            {
                return null;
            }

            var size = (uint)stream.Size;
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync(size);
            var bytes = new byte[size];
            reader.ReadBytes(bytes);
            var mime = bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50 ? "image/png"
                : bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? "image/jpeg"
                : bytes.Length > 12 && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P' ? "image/webp"
                : bytes.Length > 2 && bytes[0] == 'B' && bytes[1] == 'M' ? "image/bmp"
                : "image/jpeg";
            return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
        }
        catch (Exception ex)
        {
            Log.Debug("[média] pochette illisible : " + ex.Message);
            return null;
        }
    }

    /// <summary>Nom lisible de l'application source (« Spotify », « Microsoft Edge »…).</summary>
    internal static string? FriendlyAppName(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            return null;
        }

        try
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            {
                var info = global::Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(appId);
                var display = info?.DisplayInfo?.DisplayName;
                if (!string.IsNullOrWhiteSpace(display))
                {
                    return display;
                }
            }
        }
        catch (Exception)
        {
            // Application de bureau classique : pas d'AppInfo.
        }

        var name = appId;
        var bang = name.IndexOf('!');
        if (bang > 0)
        {
            name = name[..bang];
        }

        var underscore = name.IndexOf('_');
        if (underscore > 0)
        {
            name = name[..underscore];
        }

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        var lastDot = name.LastIndexOf('.');
        if (lastDot >= 0 && lastDot < name.Length - 1)
        {
            name = name[(lastDot + 1)..];
        }

        name = name.Replace('\\', ' ').Trim();
        return name.Length == 0 ? null : char.ToUpperInvariant(name[0]) + name[1..];
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public void Dispose()
    {
        _disposed = true;
        _debounce?.Dispose();
        if (_session is not null)
        {
            try
            {
                _session.MediaPropertiesChanged -= OnSessionChanged;
                _session.PlaybackInfoChanged -= OnSessionChanged;
                _session.TimelinePropertiesChanged -= OnSessionChanged;
            }
            catch (Exception)
            {
            }
        }

        _session = null;
        _manager = null;
    }
}
