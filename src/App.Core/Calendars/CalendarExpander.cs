namespace Haayaa.Core.Calendars;

/// <summary>
/// Occurrences des événements d'un agenda dans une période, en heure locale : répétitions (RRULE, RDATE), exceptions
/// (EXDATE), occurrences déplacées ou annulées (RECURRENCE-ID). Les répétitions sont calculées dans le fuseau de
/// l'événement (une réunion à 9 h à Paris reste à 9 h à Paris après le changement d'heure), puis converties.
/// </summary>
public static class CalendarExpander
{
    /// <summary>Nombre maximal d'occurrences renvoyées pour une période.</summary>
    public const int MaxOccurrences = 5000;

    /// <param name="from">Début de la période, heure locale.</param>
    /// <param name="to">Fin de la période (exclue), heure locale.</param>
    /// <param name="local">Fuseau de l'utilisateur (par défaut celui de Windows).</param>
    public static List<CalendarOccurrence> Expand(IcsCalendar calendar, DateTime from, DateTime to, TimeZoneInfo? local = null)
    {
        var result = new List<CalendarOccurrence>();
        if (to <= from)
        {
            return result;
        }

        var zones = new IcsTimeZones(calendar, local ?? TimeZoneInfo.Local);

        // Occurrences remplacées, par UID : retirées de leur série (la version modifiée est un événement à part).
        var replaced = calendar.Events
            .Where(e => e.RecurrenceId is not null && e.Uid.Length > 0)
            .GroupBy(e => e.Uid, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.RecurrenceId!.Value).ToList(), StringComparer.Ordinal);

        foreach (var ev in calendar.Events)
        {
            if (ev.IsCancelled)
            {
                continue;
            }

            try
            {
                var isOverride = ev.RecurrenceId is not null;
                var rule = isOverride ? null : RecurrenceRule.Parse(ev.RecurrenceRule);
                var excluded = isOverride || !replaced.TryGetValue(ev.Uid, out var ids) ? null : ids;
                AddOccurrences(ev, rule, isOverride, excluded, zones, from, to, result);
            }
            catch (Exception ex) when (ex is ArgumentException or OverflowException or InvalidOperationException)
            {
                // Événement aux dates aberrantes : ignoré, les autres sont gardés.
            }

            if (result.Count >= MaxOccurrences)
            {
                break;
            }
        }

        result.Sort((a, b) =>
        {
            var c = a.Start.CompareTo(b.Start);
            if (c != 0)
            {
                return c;
            }

            c = b.AllDay.CompareTo(a.AllDay);
            return c != 0 ? c : string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
        });
        return result;
    }

    private static void AddOccurrences(IcsEvent ev, RecurrenceRule? rule, bool isOverride, List<IcsDateTime>? replaced,
        IcsTimeZones zones, DateTime from, DateTime to, List<CalendarOccurrence> result)
    {
        var allDay = ev.IsAllDay;
        // Journée entière : dates « murales » de l'utilisateur ; sinon, heure murale du fuseau de l'événement.
        var zone = allDay ? zones.Local : zones.ZoneOf(ev.Start);
        var duration = DurationOf(ev, zones);

        DateTime EventWall(IcsDateTime d)
        {
            if (allDay)
            {
                return d.IsDate || d.TzId is null && !d.IsUtc ? d.Value.Date : zones.Local.FromUtc(zones.ToUtc(d)).Date;
            }

            if (d.IsDate)
            {
                return d.Value.Date + ev.Start.Value.TimeOfDay;
            }

            if (!d.IsUtc && !ev.Start.IsUtc && string.Equals(d.TzId, ev.Start.TzId, StringComparison.OrdinalIgnoreCase))
            {
                return d.Value;
            }

            return zone.FromUtc(zones.ToUtc(d));
        }

        var starts = new SortedSet<DateTime>();
        if (rule is null)
        {
            starts.Add(EventWall(ev.Start));
        }
        else
        {
            // Limite de la répétition dans le fuseau de l'événement (une date seule inclut toute la journée).
            DateTime? until = null;
            if (rule.Until is { } u)
            {
                until = u.IsDate ? u.Value.Date.AddDays(1).AddTicks(-1) : u.IsUtc ? zone.FromUtc(u.Value) : u.Value;
            }

            // La série est parcourue depuis son début (COUNT en dépend) ; seules les occurrences proches de la période
            // sont gardées (marge d'un jour pour les écarts de fuseau).
            var horizon = (allDay ? to.Date : zone.FromUtc(zones.Local.ToUtc(to))).AddDays(1);
            var earliest = (allDay ? from.Date : zone.FromUtc(zones.Local.ToUtc(from))) - duration - TimeSpan.FromDays(1);
            foreach (var start in rule.Occurrences(EventWall(ev.Start), until, horizon))
            {
                if (start < earliest)
                {
                    continue;
                }

                starts.Add(start);
                if (starts.Count >= MaxOccurrences)
                {
                    break;
                }
            }
        }

        if (!isOverride)
        {
            foreach (var extra in ev.RecurrenceDates)
            {
                starts.Add(EventWall(extra));
            }

            foreach (var exception in ev.ExceptionDates)
            {
                starts.Remove(EventWall(exception));
            }

            if (replaced is not null)
            {
                foreach (var id in replaced)
                {
                    starts.Remove(EventWall(id));
                }
            }
        }

        foreach (var wall in starts)
        {
            DateTime start;
            DateTime end;
            if (allDay)
            {
                start = wall.Date;
                end = start + duration;
            }
            else
            {
                var utc = zone.ToUtc(wall);
                start = zones.Local.FromUtc(utc);
                end = zones.Local.FromUtc(utc + duration);
            }

            if (start >= to)
            {
                break;
            }

            if (end > from || (end == start && start >= from))
            {
                result.Add(new CalendarOccurrence(ev.Uid, ev.Summary, ev.Location, start, end, allDay));
                if (result.Count >= MaxOccurrences)
                {
                    return;
                }
            }
        }
    }

    /// <summary>Durée d'une occurrence : DTEND − DTSTART, sinon DURATION, sinon un jour (journée entière) ou zéro.</summary>
    private static TimeSpan DurationOf(IcsEvent ev, IcsTimeZones zones)
    {
        if (ev.IsAllDay)
        {
            if (ev.End is { } end)
            {
                return TimeSpan.FromDays(Math.Max(1, (end.Value.Date - ev.Start.Value.Date).Days));
            }

            return ev.Duration is { } d && d > TimeSpan.Zero ? TimeSpan.FromDays(Math.Max(1, Math.Ceiling(d.TotalDays))) : TimeSpan.FromDays(1);
        }

        if (ev.End is { } e)
        {
            var span = zones.ToUtc(e) - zones.ToUtc(ev.Start);
            return span > TimeSpan.Zero ? span : TimeSpan.Zero;
        }

        return ev.Duration is { } dur && dur > TimeSpan.Zero ? dur : TimeSpan.Zero;
    }
}
