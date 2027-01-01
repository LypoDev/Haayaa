using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Haayaa.Core.Bridge;
using Haayaa.Core.Diagnostics;
using Haayaa.Core.Hue;
using Haayaa.Core.Permissions;
using Haayaa.Core.Storage;
using Haayaa.Host.Widgets;
using Haayaa.SystemInfo;

namespace Haayaa.Host.Services;

/// <summary>Actions du mode édition déclenchées depuis le cadre affiché dans un widget.</summary>
public interface IEditActions
{
    /// <summary>Début d'un déplacement (« move ») ou d'un redimensionnement (« resize ») à la souris.</summary>
    void BeginInteraction(WidgetHost widget, string mode);

    /// <summary>Le bouton « retirer » du cadre a été cliqué.</summary>
    void RequestRemove(WidgetHost widget);
}

/// <summary>
/// Définition de l'API <c>window.app</c> côté hôte : chaque méthode est enregistrée avec la permission
/// qu'elle exige ; le <see cref="BridgeRouter"/> vérifie la permission avant chaque appel.
/// </summary>
public sealed class BridgeApi : IDisposable
{
    public const string TopicSystem = "system";
    public const string TopicMedia = "media";
    public const string TopicCalendars = "calendars";
    public const string TopicHue = "hue";

    private readonly BridgeRouter _router;
    private readonly SubscriptionHub _hub;
    private readonly SystemMonitor _system;
    private readonly MediaSessionMonitor _media;
    private readonly CalendarService _calendars;
    private readonly HueController _hue;
    private readonly WidgetStorageService _storage;
    private readonly ThemeService _theme;
    private readonly NotificationService _notifications;
    private readonly PermissionService _permissions;
    private readonly Func<WidgetHost, JsonObject> _buildState;
    private long _lastOpen = -10_000;

    public BridgeApi(BridgeRouter router, SubscriptionHub hub, SystemMonitor system, MediaSessionMonitor media,
        CalendarService calendars, HueController hue, WidgetStorageService storage, ThemeService theme, NotificationService notifications, PermissionService permissions,
        Func<WidgetHost, JsonObject> buildState)
    {
        _router = router;
        _hub = hub;
        _system = system;
        _media = media;
        _calendars = calendars;
        _hue = hue;
        _storage = storage;
        _theme = theme;
        _notifications = notifications;
        _permissions = permissions;
        _buildState = buildState;

        _hub.TopicActivated += OnTopicActivated;
        _hub.TopicDeactivated += OnTopicDeactivated;
        _system.Updated += OnSystemUpdated;
        _media.Changed += OnMediaChanged;
        _calendars.Changed += OnCalendarsChanged;
        _hue.Changed += OnHueChanged;
    }

    /// <summary>Actions du mode édition (null tant que le mode édition n'est pas disponible).</summary>
    public IEditActions? Edit { get; set; }

    /// <summary>Ouvre Réglages › Agendas (demandé par un widget qui lit les agendas).</summary>
    public Action? OpenCalendarSettings { get; set; }

    /// <summary>Affiche l'application Hue Sync (demandé par un widget qui la pilote).</summary>
    public Action? OpenHueSync { get; set; }

    /// <summary>Réception des rapports d'autotest (mode --selftest uniquement).</summary>
    public Action<WidgetHost, JsonElement>? SelfTestReport { get; set; }

    public void Register()
    {
        var r = _router;

        // ---- Sans permission
        r.Register("host.ready", null, (ctx, _) => Task.FromResult<object?>(_buildState(Widget(ctx))));
        r.Register("permissions.list", null, (ctx, _) => Task.FromResult<object?>(ListPermissions(Widget(ctx))));
        r.Register("log", null, (ctx, p) =>
        {
            var level = BridgeRouter.OptionalString(p, "level", 16) ?? "info";
            var message = BridgeRouter.OptionalString(p, "message", 2000) ?? string.Empty;
            var line = $"[widget:{ctx.WidgetId}] {message}";
            if (level is "error" or "warn")
            {
                Log.Warn(line);
            }
            else
            {
                Log.Info(line);
            }

            return Done();
        });
        r.Register("system.unsubscribe", null, (ctx, _) =>
        {
            _hub.Remove(Widget(ctx), TopicSystem);
            return Done();
        });
        r.Register("media.unsubscribe", null, (ctx, _) =>
        {
            _hub.Remove(Widget(ctx), TopicMedia);
            return Done();
        });
        r.Register("calendars.unsubscribe", null, (ctx, _) =>
        {
            _hub.Remove(Widget(ctx), TopicCalendars);
            return Done();
        });
        r.Register("hue.unsubscribe", null, (ctx, _) =>
        {
            _hub.Remove(Widget(ctx), TopicHue);
            return Done();
        });

        // ---- system.read
        r.Register("system.get", WidgetPermissions.SystemRead, async (_, _) => await Task.Run(_system.GetSnapshot));
        r.Register("system.subscribe", WidgetPermissions.SystemRead, async (ctx, _) =>
        {
            _hub.Add(Widget(ctx), TopicSystem);
            return await Task.Run(_system.GetSnapshot);
        });

        // ---- storage
        r.Register("storage.get", WidgetPermissions.Storage, (ctx, p) =>
            Task.FromResult<object?>(_storage.Get(ctx.InstanceId, BridgeRouter.RequireString(p, "key", WidgetStorageService.MaxKeyLength))));
        r.Register("storage.set", WidgetPermissions.Storage, (ctx, p) =>
        {
            var key = BridgeRouter.RequireString(p, "key", WidgetStorageService.MaxKeyLength);
            JsonNode? value = null;
            if (BridgeRouter.TryGetProperty(p, "value", out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                value = JsonNode.Parse(v.GetRawText());
            }

            _storage.Set(ctx.InstanceId, key, value);
            return Done();
        });
        r.Register("storage.remove", WidgetPermissions.Storage, (ctx, p) =>
            Task.FromResult<object?>(_storage.Remove(ctx.InstanceId, BridgeRouter.RequireString(p, "key", WidgetStorageService.MaxKeyLength))));
        r.Register("storage.keys", WidgetPermissions.Storage, (ctx, _) => Task.FromResult<object?>(_storage.Keys(ctx.InstanceId)));
        r.Register("storage.getAll", WidgetPermissions.Storage, (ctx, _) => Task.FromResult<object?>(_storage.GetAll(ctx.InstanceId)));
        r.Register("storage.clear", WidgetPermissions.Storage, (ctx, _) =>
        {
            _storage.Clear(ctx.InstanceId);
            return Done();
        });

        // ---- theme.read
        r.Register("theme.get", WidgetPermissions.ThemeRead, (_, _) => Task.FromResult<object?>(_theme.BuildThemeReadResult()));

        // ---- notifications
        r.Register("notifications.show", WidgetPermissions.Notifications, (ctx, p) =>
        {
            var w = Widget(ctx);
            var (title, body) = ReadNotification(w, p);
            return Task.FromResult<object?>(_notifications.Show(ctx.InstanceId, title, body));
        });
        r.Register("notifications.schedule", WidgetPermissions.Notifications, (ctx, p) =>
        {
            var w = Widget(ctx);
            var (title, body) = ReadNotification(w, p);
            DateTimeOffset at;
            if (BridgeRouter.OptionalNumber(p, "at") is { } epochMs)
            {
                at = DateTimeOffset.FromUnixTimeMilliseconds((long)epochMs).ToLocalTime();
            }
            else if (BridgeRouter.OptionalNumber(p, "delay") is { } delayMs)
            {
                at = DateTimeOffset.Now.AddMilliseconds(Math.Max(0, delayMs));
            }
            else
            {
                throw new BridgeException(BridgeErrors.InvalidParams, "Indiquez « at » (date en ms) ou « delay » (délai en ms).");
            }

            if (at > DateTimeOffset.Now.AddDays(7))
            {
                throw new BridgeException(BridgeErrors.InvalidParams, "Une notification ne peut pas être programmée à plus de 7 jours.");
            }

            var id = _notifications.Schedule(ctx.InstanceId, BridgeRouter.OptionalString(p, "id", 64), at, title, body);
            return Task.FromResult<object?>(new { id, at = at.ToUnixTimeMilliseconds() });
        });
        r.Register("notifications.cancel", WidgetPermissions.Notifications, (ctx, p) =>
            Task.FromResult<object?>(_notifications.Cancel(ctx.InstanceId, BridgeRouter.RequireString(p, "id", 64))));

        // ---- media
        r.Register("media.get", WidgetPermissions.Media, async (_, _) => await _media.GetAsync());
        r.Register("media.subscribe", WidgetPermissions.Media, async (ctx, _) =>
        {
            _hub.Add(Widget(ctx), TopicMedia);
            return await _media.GetAsync();
        });
        r.Register("media.control", WidgetPermissions.Media, async (_, p) =>
        {
            var action = BridgeRouter.RequireString(p, "action", 32);
            if (action is not ("playPause" or "play" or "pause" or "next" or "previous" or "stop"))
            {
                throw new BridgeException(BridgeErrors.InvalidParams, "Action inconnue : " + action);
            }

            return await _media.ControlAsync(action);
        });

        // ---- calendars.read : événements des agendas ajoutés par l'utilisateur (jamais leurs adresses). Un widget ne
        // peut pas ajouter d'agenda : il demande seulement l'ouverture des réglages, où l'utilisateur colle le lien.
        r.Register("calendars.list", WidgetPermissions.CalendarsRead, (_, _) => Task.FromResult<object?>(_calendars.ListForWidgets()));
        r.Register("calendars.events", WidgetPermissions.CalendarsRead, async (_, p) =>
        {
            var from = ReadLocalDate(p, "from");
            var to = ReadLocalDate(p, "to");
            if (to <= from || (to - from).TotalDays > 400)
            {
                throw new BridgeException(BridgeErrors.InvalidParams, "Période invalide : « to » après « from », 400 jours au plus.");
            }

            return await _calendars.GetEventsAsync(from, to);
        });
        r.Register("calendars.subscribe", WidgetPermissions.CalendarsRead, (ctx, _) =>
        {
            _hub.Add(Widget(ctx), TopicCalendars);
            return Task.FromResult<object?>(_calendars.ListForWidgets());
        });
        r.Register("calendars.manage", WidgetPermissions.CalendarsRead, (_, _) => OpenOnce(OpenCalendarSettings));

        // ---- hue : le pont Hue (allumage, scènes) et l'application Hue Sync (synchronisation). Les liaisons n'existent que
        // tant qu'un widget est abonné ; les commandes renvoient faux si leur destinataire n'est pas joignable ou ne suit pas.
        // Un widget ne voit ni la clé ni l'adresse du pont, et l'associer demande d'appuyer sur son bouton.
        r.Register("hue.get", WidgetPermissions.Hue, (_, _) => Task.FromResult<object?>(_hue.Current));
        r.Register("hue.subscribe", WidgetPermissions.Hue, (ctx, _) =>
        {
            _hub.Add(Widget(ctx), TopicHue);
            return Task.FromResult<object?>(_hue.Current);
        });
        r.Register("hue.start", WidgetPermissions.Hue, async (_, p) => await _hue.Sync.StartSyncAsync(
            BridgeRouter.TryGetProperty(p, "mode", out var _) ? ReadChoice(p, "mode", HueSyncMessages.SyncModes) : null));
        r.Register("hue.stop", WidgetPermissions.Hue, async (_, _) => await _hue.Sync.StopSyncAsync());
        r.Register("hue.setIntensity", WidgetPermissions.Hue, async (_, p) =>
            await _hue.Sync.SetIntensityAsync(ReadChoice(p, "intensity", HueSyncMessages.Intensities)));
        r.Register("hue.setBrightness", WidgetPermissions.Hue, async (_, p) =>
            await _hue.Sync.SetBrightnessAsync(ReadPercent(p, "brightness") ??
                                               throw new BridgeException(BridgeErrors.InvalidParams, "Paramètre « brightness » (nombre) obligatoire.")));
        r.Register("hue.open", WidgetPermissions.Hue, (_, _) => OpenOnce(OpenHueSync));
        r.Register("hue.setLights", WidgetPermissions.Hue, async (_, p) => await _hue.SetLightsAsync(
            BridgeRouter.RequireString(p, "room", 64),
            ReadSwitch(p, "on"),
            ReadPercent(p, "brightness")));
        r.Register("hue.recallScene", WidgetPermissions.Hue, async (_, p) => await _hue.RecallSceneAsync(BridgeRouter.RequireString(p, "scene", 64)));
        r.Register("hue.link", WidgetPermissions.Hue, (_, _) =>
        {
            _hue.Bridge.Link();
            return Done();
        });
        r.Register("hue.cancelLink", WidgetPermissions.Hue, (_, _) =>
        {
            _hue.Bridge.CancelLink();
            return Done();
        });
        r.Register("hue.unlink", WidgetPermissions.Hue, (_, _) =>
        {
            _hue.Bridge.Unlink();
            return Done();
        });

        // ---- Mode édition (uniquement quand il est actif)
        r.Register("host.edit.begin", null, (ctx, p) =>
        {
            var w = Widget(ctx);
            if (Edit is null || !w.Monitor.IsEditing)
            {
                throw new BridgeException(BridgeErrors.Unavailable, "Le mode édition n'est pas actif.");
            }

            Edit.BeginInteraction(w, BridgeRouter.OptionalString(p, "mode", 16) == "resize" ? "resize" : "move");
            return Done();
        });
        r.Register("host.edit.remove", null, (ctx, _) =>
        {
            var w = Widget(ctx);
            if (Edit is null || !w.Monitor.IsEditing)
            {
                throw new BridgeException(BridgeErrors.Unavailable, "Le mode édition n'est pas actif.");
            }

            // Différé : la page qui a émis la demande va être détruite.
            Application.Current.Dispatcher.BeginInvoke(() => Edit.RequestRemove(w));
            return Done();
        });

        // ---- Autotest
        r.Register("host.selftest.report", null, (ctx, p) =>
        {
            if (SelfTestReport is null)
            {
                throw new BridgeException(BridgeErrors.MethodNotFound, "Méthode inconnue : host.selftest.report");
            }

            SelfTestReport(Widget(ctx), p);
            return Done();
        });
    }

    private static WidgetHost Widget(IBridgeContext ctx) =>
        ctx as WidgetHost ?? throw new BridgeException(BridgeErrors.InvalidRequest, "Contexte d'appel invalide.");

    private static Task<object?> Done() => Task.FromResult<object?>(null);

    /// <summary>Ouvre une fenêtre à la demande d'un widget : au plus une toutes les deux secondes, pour ne pas harceler l'utilisateur.</summary>
    private Task<object?> OpenOnce(Action? open)
    {
        if (open is not null && Environment.TickCount64 - _lastOpen > 2000)
        {
            _lastOpen = Environment.TickCount64;
            Application.Current.Dispatcher.BeginInvoke(open);
        }

        return Done();
    }

    private static string ReadChoice(JsonElement p, string name, IReadOnlyList<string> choices)
    {
        var value = BridgeRouter.RequireString(p, name, 32);
        return choices.Contains(value)
            ? value
            : throw new BridgeException(BridgeErrors.InvalidParams, $"« {name} » : valeur attendue parmi {string.Join(", ", choices)}.");
    }

    /// <summary>Vrai ou faux (null : absent).</summary>
    private static bool? ReadSwitch(JsonElement p, string name) =>
        !BridgeRouter.TryGetProperty(p, name, out var value) || value.ValueKind == JsonValueKind.Null ? null
        : value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean()
        : throw new BridgeException(BridgeErrors.InvalidParams, $"« {name} » : true ou false attendu.");

    /// <summary>Nombre de 0 à 100 (null : absent).</summary>
    private static int? ReadPercent(JsonElement p, string name) => BridgeRouter.OptionalNumber(p, name) switch
    {
        null => null,
        >= 0 and <= 100 and var value => (int)Math.Round(value),
        _ => throw new BridgeException(BridgeErrors.InvalidParams, $"« {name} » : nombre de 0 à 100 attendu."),
    };

    /// <summary>Date ou date-heure locale : « 2026-12-01 » ou « 2026-12-01T08:00:00 » (sans fuseau).</summary>
    private static DateTime ReadLocalDate(JsonElement p, string name)
    {
        var text = BridgeRouter.RequireString(p, name, 40);
        if (DateTime.TryParseExact(text, new[] { "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss" },
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var value))
        {
            return value;
        }

        throw new BridgeException(BridgeErrors.InvalidParams, $"« {name} » : date attendue au format 2026-12-01 ou 2026-12-01T08:00.");
    }

    private object ListPermissions(WidgetHost w)
    {
        return w.Package.Manifest.Permissions
            .Distinct(StringComparer.Ordinal)
            .Select(p =>
            {
                var info = WidgetPermissions.Describe(p);
                return new
                {
                    id = p,
                    title = info.Title,
                    description = info.Description,
                    known = WidgetPermissions.IsKnown(p),
                    granted = w.HasPermission(p),
                    decided = _permissions.GetDecision(w.WidgetId, p) is not null,
                };
            })
            .ToList();
    }

    private static (string Title, string Body) ReadNotification(WidgetHost w, JsonElement p)
    {
        var title = BridgeRouter.OptionalString(p, "title", 200);
        var body = BridgeRouter.OptionalString(p, "body", 1000) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(body))
        {
            throw new BridgeException(BridgeErrors.InvalidParams, "« title » ou « body » est obligatoire.");
        }

        return (string.IsNullOrWhiteSpace(title) ? w.Package.Manifest.Name : title!, body);
    }

    // ------------------------------------------------------------------ Flux

    private void OnTopicActivated(string topic)
    {
        switch (topic)
        {
            case TopicSystem:
                _system.AddSubscriber();
                break;
            case TopicMedia:
                _ = _media.AddSubscriberAsync();
                break;
            case TopicHue:
                _hue.Start();
                break;
        }
    }

    private void OnTopicDeactivated(string topic)
    {
        switch (topic)
        {
            case TopicSystem:
                _system.RemoveSubscriber();
                break;
            case TopicMedia:
                _media.RemoveSubscriber();
                break;
            case TopicHue:
                _hue.Stop();
                break;
        }
    }

    private void OnSystemUpdated(SystemSnapshot snapshot)
    {
        Application.Current?.Dispatcher.BeginInvoke(() => Broadcast(TopicSystem, WidgetPermissions.SystemRead, "system.update", snapshot));
    }

    private void OnMediaChanged(MediaState? state)
    {
        Application.Current?.Dispatcher.BeginInvoke(() => Broadcast(TopicMedia, WidgetPermissions.Media, "media.update", state));
    }

    private void OnCalendarsChanged()
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
            Broadcast(TopicCalendars, WidgetPermissions.CalendarsRead, "calendars.update", _calendars.ListForWidgets()));
    }

    private void OnHueChanged()
    {
        Application.Current?.Dispatcher.BeginInvoke(() => Broadcast(TopicHue, WidgetPermissions.Hue, "hue.update", _hue.Current));
    }

    /// <summary>Diffuse un événement aux abonnés d'un flux qui ont (toujours) la permission requise.</summary>
    private void Broadcast(string topic, string permission, string eventName, object? data)
    {
        var subscribers = _hub.Subscribers(topic);
        if (subscribers.Count == 0)
        {
            return;
        }

        var json = BridgeRouter.EventMessage(eventName, data);
        foreach (var w in subscribers)
        {
            if (w.HasPermission(permission))
            {
                w.PostMessageJson(json);
            }
            else
            {
                _hub.Remove(w, topic);
            }
        }
    }

    public void Dispose()
    {
        _hub.TopicActivated -= OnTopicActivated;
        _hub.TopicDeactivated -= OnTopicDeactivated;
        _system.Updated -= OnSystemUpdated;
        _media.Changed -= OnMediaChanged;
        _calendars.Changed -= OnCalendarsChanged;
        _hue.Changed -= OnHueChanged;
    }
}
