namespace Haayaa.Core.Calendars;

/// <summary>Fuseau horaire d'une date-heure d'agenda : conversions entre heure murale et heure UTC.</summary>
internal abstract class CalendarZone
{
    public abstract DateTime ToUtc(DateTime wall);

    public abstract DateTime FromUtc(DateTime utc);
}

/// <summary>Fuseau connu de Windows (identifiant Windows, ou IANA converti par le système).</summary>
internal sealed class SystemCalendarZone(TimeZoneInfo zone) : CalendarZone
{
    public TimeZoneInfo Zone { get; } = zone;

    public override DateTime ToUtc(DateTime wall)
    {
        var w = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        try
        {
            // Heure « sautée » au passage à l'heure d'été (02:30 un dernier dimanche de mars) : on avance d'une heure.
            if (Zone.IsInvalidTime(w))
            {
                w = w.AddHours(1);
            }

            return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(w, Zone), DateTimeKind.Utc);
        }
        catch (ArgumentException)
        {
            return DateTime.SpecifyKind(w - Zone.BaseUtcOffset, DateTimeKind.Utc);
        }
    }

    public override DateTime FromUtc(DateTime utc) =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone), DateTimeKind.Unspecified);
}

/// <summary>
/// Fuseau défini par le fichier (VTIMEZONE), quand Windows ne connaît pas son identifiant (« Customized Time Zone »,
/// nom affiché d'Outlook dans une autre langue…) : décalages STANDARD/DAYLIGHT et règles annuelles de changement d'heure.
/// </summary>
internal sealed class DefinedCalendarZone : CalendarZone
{
    private readonly List<(IcsTimeZonePart Part, RecurrenceRule? Rule, TimeSpan Offset)> _parts;
    private readonly Dictionary<int, List<(DateTime Onset, TimeSpan Offset)>> _onsets = new();
    private readonly Dictionary<int, TimeSpan> _carryIn = new();
    private readonly TimeSpan _fallback;
    private readonly int _firstYear;

    public DefinedCalendarZone(IcsTimeZone definition)
    {
        _parts = definition.Parts
            .Where(p => p.OffsetTo is not null)
            .Select(p => (p, RecurrenceRule.Parse(p.Rule), p.OffsetTo!.Value))
            .ToList();
        var standard = _parts.FirstOrDefault(p => !p.Part.IsDaylight);
        _fallback = standard.Part is not null ? standard.Offset : _parts.Count > 0 ? _parts[0].Offset : TimeSpan.Zero;
        _firstYear = _parts.Count > 0 ? Math.Max(1, _parts.Min(p => p.Part.Start.Year)) : 1;
    }

    public override DateTime ToUtc(DateTime wall) => DateTime.SpecifyKind(wall - OffsetAt(wall), DateTimeKind.Utc);

    public override DateTime FromUtc(DateTime utc)
    {
        var guess = utc + OffsetAt(utc + _fallback);
        return DateTime.SpecifyKind(utc + OffsetAt(guess), DateTimeKind.Unspecified);
    }

    /// <summary>Décalage en vigueur à une heure murale : celui du dernier changement d'heure qui la précède.</summary>
    internal TimeSpan OffsetAt(DateTime wall)
    {
        var list = OnsetsOf(wall.Year);
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (list[i].Onset <= wall)
            {
                return list[i].Offset;
            }
        }

        return CarryIn(wall.Year);
    }

    /// <summary>Décalage en vigueur au 1er janvier : celui du dernier changement des années précédentes.</summary>
    private TimeSpan CarryIn(int year)
    {
        if (_carryIn.TryGetValue(year, out var cached))
        {
            return cached;
        }

        var offset = _fallback;
        for (var y = year - 1; y >= _firstYear; y--)
        {
            var list = OnsetsOf(y);
            if (list.Count > 0)
            {
                offset = list[^1].Offset;
                break;
            }
        }

        _carryIn[year] = offset;
        return offset;
    }

    private List<(DateTime Onset, TimeSpan Offset)> OnsetsOf(int year)
    {
        if (_onsets.TryGetValue(year, out var cached))
        {
            return cached;
        }

        var list = new List<(DateTime, TimeSpan)>();
        foreach (var (part, rule, offset) in _parts)
        {
            if (part.Start.Year == year)
            {
                list.Add((part.Start, offset));
            }

            if (rule is null)
            {
                continue;
            }

            var until = rule.Until?.Value;
            foreach (var onset in rule.DatesInYear(part.Start, year))
            {
                if (onset > part.Start && (until is null || onset <= until))
                {
                    list.Add((onset, offset));
                }
            }
        }

        list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        _onsets[year] = list;
        return list;
    }
}

/// <summary>
/// Fuseaux d'un agenda : identifiants IANA (« Europe/Paris », Google) ou Windows (« Romance Standard Time »,
/// Outlook) reconnus par le système, sinon définition VTIMEZONE du fichier. Les heures « flottantes » (sans fuseau)
/// et les identifiants inconnus sans définition sont lus dans le fuseau de l'utilisateur.
/// </summary>
internal sealed class IcsTimeZones
{
    private readonly IcsCalendar _calendar;
    private readonly Dictionary<string, CalendarZone> _zones = new(StringComparer.OrdinalIgnoreCase);

    public IcsTimeZones(IcsCalendar calendar, TimeZoneInfo local)
    {
        _calendar = calendar;
        Local = new SystemCalendarZone(local);
    }

    /// <summary>Fuseau de l'utilisateur (heures flottantes et affichage).</summary>
    public CalendarZone Local { get; }

    public static CalendarZone Utc { get; } = new SystemCalendarZone(TimeZoneInfo.Utc);

    /// <summary>Fuseau dans lequel une date-heure est écrite.</summary>
    public CalendarZone ZoneOf(IcsDateTime value) => value.IsUtc ? Utc : value.TzId is null ? Local : Resolve(value.TzId);

    /// <summary>Instant UTC d'une date-heure de l'agenda.</summary>
    public DateTime ToUtc(IcsDateTime value) => ZoneOf(value).ToUtc(value.Value);

    private CalendarZone Resolve(string tzid)
    {
        if (_zones.TryGetValue(tzid, out var zone))
        {
            return zone;
        }

        if (FindSystemZone(tzid) is { } system)
        {
            zone = new SystemCalendarZone(system);
        }
        else if (_calendar.TimeZones.TryGetValue(tzid, out var definition) && definition.Parts.Any(p => p.OffsetTo is not null))
        {
            zone = new DefinedCalendarZone(definition);
        }
        else
        {
            zone = Local;
        }

        _zones[tzid] = zone;
        return zone;
    }

    /// <summary>Fuseau du système correspondant à un identifiant d'agenda, ou null.</summary>
    internal static TimeZoneInfo? FindSystemZone(string tzid)
    {
        var id = tzid.Trim();
        if (id.Length == 0)
        {
            return null;
        }

        if (id.Equals("UTC", StringComparison.OrdinalIgnoreCase) || id.Equals("GMT", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("Z", StringComparison.OrdinalIgnoreCase) || id.Equals("Etc/UTC", StringComparison.OrdinalIgnoreCase) ||
            id.Equals("Etc/GMT", StringComparison.OrdinalIgnoreCase) || id.Equals("Coordinated Universal Time", StringComparison.OrdinalIgnoreCase))
        {
            return TimeZoneInfo.Utc;
        }

        try
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
            {
                return zone;
            }

            if (TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var windowsId) && TimeZoneInfo.TryFindSystemTimeZoneById(windowsId, out zone))
            {
                return zone;
            }

            // Outlook écrit parfois le nom affiché : « (UTC+01:00) Amsterdam, Berlin, Berne, Rome, Stockholm, Vienne ».
            foreach (var candidate in TimeZoneInfo.GetSystemTimeZones())
            {
                if (candidate.DisplayName.Equals(id, StringComparison.OrdinalIgnoreCase) ||
                    candidate.StandardName.Equals(id, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidTimeZoneException or System.Security.SecurityException)
        {
            // Identifiant illisible : traité comme inconnu.
        }

        return null;
    }
}
