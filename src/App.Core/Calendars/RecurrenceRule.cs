using System.Globalization;

namespace Haayaa.Core.Calendars;

public enum RecurrenceFrequency
{
    Daily,
    Weekly,
    Monthly,
    Yearly,
}

/// <summary>
/// Règle de répétition iCalendar (RRULE) : la partie qu'emploient les agendas courants. FREQ quotidienne à annuelle,
/// INTERVAL, COUNT, UNTIL, BYDAY (avec rang : « 2TU », « -1FR »), BYMONTHDAY, BYMONTH, BYSETPOS et WKST. Les
/// répétitions plus fines qu'un jour (HOURLY…) ne sont pas prises en charge : l'événement n'a alors qu'une occurrence.
/// </summary>
public sealed class RecurrenceRule
{
    /// <summary>Nombre maximal de périodes parcourues (protection contre une règle sans fin ni limite utile).</summary>
    private const int MaxPeriods = 50_000;

    public RecurrenceFrequency Frequency { get; private init; }

    public int Interval { get; private init; } = 1;

    public int? Count { get; private init; }

    public IcsDateTime? Until { get; private init; }

    /// <summary>Jours (rang 0 : tous ceux de la période ; 2 : le deuxième ; -1 : le dernier).</summary>
    public IReadOnlyList<(int Ordinal, DayOfWeek Day)> ByDay { get; private init; } = Array.Empty<(int, DayOfWeek)>();

    public IReadOnlyList<int> ByMonthDay { get; private init; } = Array.Empty<int>();

    public IReadOnlyList<int> ByMonth { get; private init; } = Array.Empty<int>();

    public IReadOnlyList<int> BySetPos { get; private init; } = Array.Empty<int>();

    public DayOfWeek WeekStart { get; private init; } = DayOfWeek.Monday;

    /// <summary>Analyse « FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE ». Null si la règle est absente ou non prise en charge.</summary>
    public static RecurrenceRule? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        RecurrenceFrequency? frequency = null;
        var interval = 1;
        int? count = null;
        IcsDateTime? until = null;
        var byDay = new List<(int, DayOfWeek)>();
        var byMonthDay = new List<int>();
        var byMonth = new List<int>();
        var bySetPos = new List<int>();
        var weekStart = DayOfWeek.Monday;

        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = part[..eq].ToUpperInvariant();
            var value = part[(eq + 1)..].Trim();
            switch (key)
            {
                case "FREQ":
                    frequency = value.ToUpperInvariant() switch
                    {
                        "DAILY" => RecurrenceFrequency.Daily,
                        "WEEKLY" => RecurrenceFrequency.Weekly,
                        "MONTHLY" => RecurrenceFrequency.Monthly,
                        "YEARLY" => RecurrenceFrequency.Yearly,
                        _ => null,
                    };
                    if (frequency is null)
                    {
                        return null;
                    }

                    break;
                case "INTERVAL":
                    if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i >= 1)
                    {
                        interval = i;
                    }

                    break;
                case "COUNT":
                    if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var c) && c >= 1)
                    {
                        count = c;
                    }

                    break;
                case "UNTIL":
                    if (IcsParser.TryParseDateTime(value, new Dictionary<string, string>(), out var u))
                    {
                        until = u;
                    }

                    break;
                case "BYDAY":
                    foreach (var item in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (TryParseDay(item, out var ordinal, out var day))
                        {
                            byDay.Add((ordinal, day));
                        }
                    }

                    break;
                case "BYMONTHDAY":
                    byMonthDay.AddRange(ParseInts(value).Where(d => d is >= -31 and <= 31 and not 0));
                    break;
                case "BYMONTH":
                    byMonth.AddRange(ParseInts(value).Where(m => m is >= 1 and <= 12));
                    break;
                case "BYSETPOS":
                    bySetPos.AddRange(ParseInts(value).Where(p => p is >= -366 and <= 366 and not 0));
                    break;
                case "WKST":
                    if (TryParseDay(value, out _, out var wkst))
                    {
                        weekStart = wkst;
                    }

                    break;
            }
        }

        return frequency is null
            ? null
            : new RecurrenceRule
            {
                Frequency = frequency.Value,
                Interval = interval,
                Count = count,
                Until = until,
                ByDay = byDay,
                ByMonthDay = byMonthDay,
                ByMonth = byMonth,
                BySetPos = bySetPos,
                WeekStart = weekStart,
            };
    }

    /// <summary>
    /// Débuts des occurrences, en heure murale du fuseau de l'événement, dans l'ordre : <paramref name="start"/> (toujours
    /// la première), puis les suivantes jusqu'à <paramref name="until"/> (UNTIL converti, inclus), COUNT occurrences au
    /// plus, et pas au-delà de <paramref name="horizon"/>.
    /// </summary>
    public IEnumerable<DateTime> Occurrences(DateTime start, DateTime? until, DateTime horizon)
    {
        if (until is { } u0 && start > u0)
        {
            yield break;
        }

        yield return start;
        var emitted = 1;
        if (Count is { } max0 && emitted >= max0)
        {
            yield break;
        }

        // La période de DTSTART (période 0) est parcourue aussi : « BYDAY=TU,SU » démarrant un mardi a encore son
        // dimanche dans la même semaine.
        var time = start.TimeOfDay;
        for (var period = 0; period < MaxPeriods; period++)
        {
            var periodStart = PeriodStart(start, period * Interval);
            if (periodStart is null || periodStart.Value > horizon || (until is { } ue && periodStart.Value > ue))
            {
                yield break;
            }

            var candidates = Candidates(start, periodStart.Value);
            if (BySetPos.Count > 0)
            {
                candidates = ApplySetPos(candidates);
            }

            foreach (var date in candidates)
            {
                var occurrence = date + time;
                if (occurrence <= start)
                {
                    continue;
                }

                if ((until is { } u && occurrence > u) || occurrence > horizon)
                {
                    yield break;
                }

                yield return occurrence;
                emitted++;
                if (Count is { } max && emitted >= max)
                {
                    yield break;
                }
            }
        }
    }

    /// <summary>
    /// Dates d'une règle annuelle dans une année donnée (heure de <paramref name="start"/>), sans tenir compte de
    /// COUNT : sert aux changements d'heure des fuseaux définis dans le fichier (« le dernier dimanche de mars »).
    /// </summary>
    internal IEnumerable<DateTime> DatesInYear(DateTime start, int year)
    {
        if (Frequency != RecurrenceFrequency.Yearly || year < 1 || year > 9998)
        {
            return Array.Empty<DateTime>();
        }

        return Candidates(start, new DateTime(year, 1, 1)).Select(d => d + start.TimeOfDay);
    }

    /// <summary>Premier jour de la période décalée de <paramref name="offset"/> périodes (null hors des dates possibles).</summary>
    private DateTime? PeriodStart(DateTime start, int offset)
    {
        try
        {
            return Frequency switch
            {
                RecurrenceFrequency.Daily => start.Date.AddDays(offset),
                RecurrenceFrequency.Weekly => StartOfWeek(start.Date).AddDays(7.0 * offset),
                RecurrenceFrequency.Monthly => new DateTime(start.Year, start.Month, 1).AddMonths(offset),
                _ => new DateTime(start.Year, 1, 1).AddYears(offset),
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// Jours de la période qui correspondent à la règle, du plus tôt au plus tard (ceux qui précèdent DTSTART sont
    /// écartés par l'appelant).
    /// </summary>
    private List<DateTime> Candidates(DateTime start, DateTime periodStart)
    {
        switch (Frequency)
        {
            case RecurrenceFrequency.Daily:
                return MatchesFilters(periodStart, dayFilter: true) ? new List<DateTime> { periodStart } : new List<DateTime>();

            case RecurrenceFrequency.Weekly:
            {
                var days = ByDay.Count > 0 ? ByDay.Select(d => d.Day).Distinct() : new[] { start.DayOfWeek };
                return days
                    .Select(d => periodStart.AddDays(((int)d - (int)WeekStart + 7) % 7))
                    .Where(d => MatchesFilters(d, dayFilter: false))
                    .OrderBy(d => d)
                    .ToList();
            }

            case RecurrenceFrequency.Monthly:
                return ByMonth.Count > 0 && !ByMonth.Contains(periodStart.Month)
                    ? new List<DateTime>()
                    : MonthDays(start, periodStart.Year, periodStart.Month);

            default:
            {
                var year = periodStart.Year;
                var result = new List<DateTime>();
                if (ByMonth.Count == 0 && ByMonthDay.Count == 0 && ByDay.Count > 0)
                {
                    // « BYDAY=20MO » sans mois : rangs comptés dans l'année.
                    result.AddRange(OrdinalDays(new DateTime(year, 1, 1), new DateTime(year, 12, 31)));
                }
                else
                {
                    var months = ByMonth.Count > 0 ? ByMonth.Distinct().OrderBy(m => m) : new[] { start.Month }.AsEnumerable();
                    foreach (var month in months)
                    {
                        result.AddRange(MonthDays(start, year, month));
                    }
                }

                return result.Distinct().OrderBy(d => d).ToList();
            }
        }
    }

    /// <summary>Jours d'un mois retenus par BYMONTHDAY et BYDAY (à défaut, le jour du mois de DTSTART).</summary>
    private List<DateTime> MonthDays(DateTime start, int year, int month)
    {
        var daysInMonth = DateTime.DaysInMonth(year, month);
        List<DateTime> result;
        if (ByMonthDay.Count > 0)
        {
            result = ByMonthDay
                .Select(d => d > 0 ? d : daysInMonth + d + 1)
                .Where(d => d >= 1 && d <= daysInMonth)
                .Select(d => new DateTime(year, month, d))
                .Where(d => ByDay.Count == 0 || ByDay.Any(b => b.Day == d.DayOfWeek))
                .ToList();
        }
        else if (ByDay.Count > 0)
        {
            result = OrdinalDays(new DateTime(year, month, 1), new DateTime(year, month, daysInMonth));
        }
        else
        {
            // Le 31 n'existe pas tous les mois : ces mois-là n'ont pas d'occurrence (RFC 5545).
            result = start.Day <= daysInMonth ? new List<DateTime> { new(year, month, start.Day) } : new List<DateTime>();
        }

        return result.Distinct().OrderBy(d => d).ToList();
    }

    /// <summary>Jours BYDAY entre deux dates : tous (rang 0), le n-ième (rang n) ou le n-ième en partant de la fin (rang -n).</summary>
    private List<DateTime> OrdinalDays(DateTime first, DateTime last)
    {
        var result = new List<DateTime>();
        foreach (var (ordinal, day) in ByDay)
        {
            var all = new List<DateTime>();
            for (var d = first.AddDays(((int)day - (int)first.DayOfWeek + 7) % 7); d <= last; d = d.AddDays(7))
            {
                all.Add(d);
            }

            if (ordinal == 0)
            {
                result.AddRange(all);
            }
            else if (ordinal > 0 && ordinal <= all.Count)
            {
                result.Add(all[ordinal - 1]);
            }
            else if (ordinal < 0 && -ordinal <= all.Count)
            {
                result.Add(all[all.Count + ordinal]);
            }
        }

        return result;
    }

    private bool MatchesFilters(DateTime day, bool dayFilter)
    {
        if (ByMonth.Count > 0 && !ByMonth.Contains(day.Month))
        {
            return false;
        }

        if (ByMonthDay.Count > 0)
        {
            var daysInMonth = DateTime.DaysInMonth(day.Year, day.Month);
            if (!ByMonthDay.Any(d => (d > 0 ? d : daysInMonth + d + 1) == day.Day))
            {
                return false;
            }
        }

        return !dayFilter || ByDay.Count == 0 || ByDay.Any(b => b.Day == day.DayOfWeek);
    }

    private List<DateTime> ApplySetPos(List<DateTime> candidates)
    {
        var result = new List<DateTime>();
        foreach (var pos in BySetPos)
        {
            var index = pos > 0 ? pos - 1 : candidates.Count + pos;
            if (index >= 0 && index < candidates.Count)
            {
                result.Add(candidates[index]);
            }
        }

        return result.Distinct().OrderBy(d => d).ToList();
    }

    private DateTime StartOfWeek(DateTime day) => day.AddDays(-(((int)day.DayOfWeek - (int)WeekStart + 7) % 7));

    private static IEnumerable<int> ParseInts(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .Where(n => n != 0);

    /// <summary>« MO », « 2TU », « -1FR », « +3SA ».</summary>
    private static bool TryParseDay(string item, out int ordinal, out DayOfWeek day)
    {
        ordinal = 0;
        day = DayOfWeek.Monday;
        var s = item.Trim().ToUpperInvariant();
        if (s.Length < 2)
        {
            return false;
        }

        var code = s[^2..];
        DayOfWeek? parsed = code switch
        {
            "MO" => DayOfWeek.Monday,
            "TU" => DayOfWeek.Tuesday,
            "WE" => DayOfWeek.Wednesday,
            "TH" => DayOfWeek.Thursday,
            "FR" => DayOfWeek.Friday,
            "SA" => DayOfWeek.Saturday,
            "SU" => DayOfWeek.Sunday,
            _ => null,
        };
        if (parsed is null)
        {
            return false;
        }

        day = parsed.Value;
        var prefix = s[..^2];
        if (prefix.Length == 0)
        {
            return true;
        }

        return int.TryParse(prefix, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out ordinal) && ordinal is >= -53 and <= 53;
    }
}
