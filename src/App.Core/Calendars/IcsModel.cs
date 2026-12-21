namespace Haayaa.Core.Calendars;

/// <summary>
/// Date (« 20261224 ») ou date-heure (« 20261224T183000 ») d'un fichier iCalendar, telle qu'écrite : heure « murale »
/// du fuseau <see cref="TzId"/>, heure UTC (<see cref="IsUtc"/>, suffixe Z) ou heure « flottante » (sans fuseau : celle
/// de l'utilisateur).
/// </summary>
public readonly record struct IcsDateTime(DateTime Value, bool IsDate, bool IsUtc, string? TzId);

/// <summary>Événement (VEVENT) d'un agenda iCalendar.</summary>
public sealed class IcsEvent
{
    public string Uid { get; set; } = string.Empty;

    public string Summary { get; set; } = string.Empty;

    public string? Location { get; set; }

    public IcsDateTime Start { get; set; }

    public IcsDateTime? End { get; set; }

    public TimeSpan? Duration { get; set; }

    /// <summary>Règle de répétition (RRULE), texte brut.</summary>
    public string? RecurrenceRule { get; set; }

    /// <summary>Occurrences supprimées (EXDATE).</summary>
    public List<IcsDateTime> ExceptionDates { get; } = new();

    /// <summary>Occurrences ajoutées (RDATE).</summary>
    public List<IcsDateTime> RecurrenceDates { get; } = new();

    /// <summary>Occurrence d'un événement répété que cet événement remplace (RECURRENCE-ID), s'il y a lieu.</summary>
    public IcsDateTime? RecurrenceId { get; set; }

    /// <summary>Événement annulé (STATUS:CANCELLED).</summary>
    public bool IsCancelled { get; set; }

    /// <summary>Événement « journée entière » (dates sans heure).</summary>
    public bool IsAllDay => Start.IsDate;
}

/// <summary>Partie STANDARD ou DAYLIGHT d'une définition de fuseau horaire (VTIMEZONE).</summary>
public sealed class IcsTimeZonePart
{
    public bool IsDaylight { get; init; }

    /// <summary>Début de validité, heure locale d'avant le changement (DTSTART).</summary>
    public DateTime Start { get; set; }

    /// <summary>Décalage par rapport à UTC après le changement (TZOFFSETTO).</summary>
    public TimeSpan? OffsetTo { get; set; }

    /// <summary>Règle annuelle du changement d'heure (RRULE), texte brut.</summary>
    public string? Rule { get; set; }
}

/// <summary>Définition d'un fuseau horaire (VTIMEZONE), utilisée quand son identifiant est inconnu de Windows.</summary>
public sealed class IcsTimeZone
{
    public string Id { get; set; } = string.Empty;

    public List<IcsTimeZonePart> Parts { get; } = new();
}

/// <summary>Contenu d'un fichier iCalendar (.ics) : nom de l'agenda, événements et fuseaux horaires définis.</summary>
public sealed class IcsCalendar
{
    /// <summary>Nom de l'agenda (X-WR-CALNAME), s'il est fourni.</summary>
    public string? Name { get; set; }

    public List<IcsEvent> Events { get; } = new();

    public Dictionary<string, IcsTimeZone> TimeZones { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Occurrence d'un événement dans l'heure locale de l'utilisateur. Journée entière : <see cref="Start"/> et
/// <see cref="End"/> sont des dates (minuit), la fin étant exclue.
/// </summary>
public sealed record CalendarOccurrence(string Uid, string Title, string? Location, DateTime Start, DateTime End, bool AllDay);
