using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Haayaa.Core.Calendars;

/// <summary>
/// Lecture d'un fichier iCalendar (RFC 5545), tel que l'exportent Google Agenda, Outlook ou Apple Calendrier :
/// lignes repliées, paramètres entre guillemets, textes échappés, dates en UTC, dans un fuseau (TZID) ou flottantes.
/// Tolérante : une ligne ou un événement illisible est ignoré, le reste est gardé.
/// </summary>
public static partial class IcsParser
{
    /// <summary>Nombre maximal d'événements lus (protection contre un fichier démesuré).</summary>
    public const int MaxEvents = 20000;

    public static IcsCalendar Parse(string text)
    {
        var calendar = new IcsCalendar();
        var components = new Stack<string>();
        IcsEvent? ev = null;
        IcsTimeZone? zone = null;
        IcsTimeZonePart? part = null;

        foreach (var line in Unfold(text))
        {
            if (!TryParseLine(line, out var name, out var parameters, out var value))
            {
                continue;
            }

            if (name == "BEGIN")
            {
                var component = value.Trim().ToUpperInvariant();
                components.Push(component);
                switch (component)
                {
                    case "VEVENT":
                        ev = new IcsEvent();
                        break;
                    case "VTIMEZONE":
                        zone = new IcsTimeZone();
                        break;
                    case "STANDARD" or "DAYLIGHT" when zone is not null:
                        part = new IcsTimeZonePart { IsDaylight = component == "DAYLIGHT" };
                        break;
                }

                continue;
            }

            if (name == "END")
            {
                var component = value.Trim().ToUpperInvariant();
                while (components.Count > 0 && components.Pop() != component)
                {
                    // Composant mal fermé : on remonte jusqu'à celui qui se termine.
                }

                switch (component)
                {
                    case "VEVENT" when ev is not null:
                        if (ev.Start.Value != default && calendar.Events.Count < MaxEvents)
                        {
                            calendar.Events.Add(ev);
                        }

                        ev = null;
                        break;
                    case "STANDARD" or "DAYLIGHT" when zone is not null && part is not null:
                        zone.Parts.Add(part);
                        part = null;
                        break;
                    case "VTIMEZONE" when zone is not null:
                        if (zone.Id.Length > 0)
                        {
                            calendar.TimeZones[zone.Id] = zone;
                        }

                        zone = null;
                        break;
                }

                continue;
            }

            var current = components.Count > 0 ? components.Peek() : string.Empty;
            if (current == "VEVENT" && ev is not null)
            {
                ReadEventProperty(ev, name, parameters, value);
            }
            else if (current is "STANDARD" or "DAYLIGHT" && part is not null)
            {
                ReadTimeZonePart(part, name, value);
            }
            else if (current == "VTIMEZONE" && zone is not null && name == "TZID")
            {
                zone.Id = NormalizeTzId(value) ?? string.Empty;
            }
            else if (current == "VCALENDAR" && name == "X-WR-CALNAME")
            {
                var calName = Unescape(value);
                calendar.Name = calName.Length > 0 ? calName : null;
            }
        }

        return calendar;
    }

    private static void ReadEventProperty(IcsEvent ev, string name, Dictionary<string, string> parameters, string value)
    {
        switch (name)
        {
            case "UID":
                ev.Uid = value.Trim();
                break;
            case "SUMMARY":
                ev.Summary = Unescape(value);
                break;
            case "LOCATION":
                var location = Unescape(value);
                ev.Location = location.Length > 0 ? location : null;
                break;
            case "DTSTART":
                if (TryParseDateTime(value, parameters, out var start))
                {
                    ev.Start = start;
                }

                break;
            case "DTEND":
                if (TryParseDateTime(value, parameters, out var end))
                {
                    ev.End = end;
                }

                break;
            case "DURATION":
                ev.Duration = ParseDuration(value);
                break;
            case "RRULE":
                ev.RecurrenceRule = value.Trim();
                break;
            case "EXDATE":
                ev.ExceptionDates.AddRange(ParseDateList(value, parameters));
                break;
            case "RDATE":
                if (!parameters.TryGetValue("VALUE", out var kind) || !kind.Equals("PERIOD", StringComparison.OrdinalIgnoreCase))
                {
                    ev.RecurrenceDates.AddRange(ParseDateList(value, parameters));
                }

                break;
            case "RECURRENCE-ID":
                if (TryParseDateTime(value, parameters, out var recurrenceId))
                {
                    ev.RecurrenceId = recurrenceId;
                }

                break;
            case "STATUS":
                ev.IsCancelled = value.Trim().Equals("CANCELLED", StringComparison.OrdinalIgnoreCase);
                break;
        }
    }

    private static void ReadTimeZonePart(IcsTimeZonePart part, string name, string value)
    {
        switch (name)
        {
            case "DTSTART":
                if (TryParseDateTime(value, new Dictionary<string, string>(), out var start))
                {
                    part.Start = start.Value;
                }

                break;
            case "TZOFFSETTO":
                part.OffsetTo = ParseOffset(value);
                break;
            case "RRULE":
                part.Rule = value.Trim();
                break;
        }
    }

    // ------------------------------------------------------------------ Lignes

    /// <summary>Lignes logiques : une ligne qui commence par une espace ou une tabulation prolonge la précédente.</summary>
    internal static IEnumerable<string> Unfold(string text)
    {
        var current = new StringBuilder();
        var has = false;
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } raw)
        {
            if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t'))
            {
                if (has)
                {
                    current.Append(raw, 1, raw.Length - 1);
                }

                continue;
            }

            if (has)
            {
                yield return current.ToString();
            }

            current.Clear().Append(raw);
            has = true;
        }

        if (has)
        {
            yield return current.ToString();
        }
    }

    /// <summary>« NOM;PARAM=valeur;PARAM2="a:b":valeur » : deux-points et points-virgules entre guillemets ignorés.</summary>
    internal static bool TryParseLine(string line, out string name, out Dictionary<string, string> parameters, out string value)
    {
        name = string.Empty;
        value = string.Empty;
        parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var inQuotes = false;
        var colon = -1;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (c == ':' && !inQuotes)
            {
                colon = i;
                break;
            }
        }

        if (colon <= 0)
        {
            return false;
        }

        value = line[(colon + 1)..];
        var parts = SplitOutsideQuotes(line[..colon], ';');
        name = parts[0].Trim().ToUpperInvariant();
        for (var i = 1; i < parts.Count; i++)
        {
            var eq = parts[i].IndexOf('=');
            if (eq > 0)
            {
                parameters[parts[i][..eq].Trim()] = parts[i][(eq + 1)..].Trim().Trim('"');
            }
        }

        return name.Length > 0;
    }

    private static List<string> SplitOutsideQuotes(string s, char separator)
    {
        var result = new List<string>();
        var inQuotes = false;
        var start = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (s[i] == separator && !inQuotes)
            {
                result.Add(s[start..i]);
                start = i + 1;
            }
        }

        result.Add(s[start..]);
        return result;
    }

    /// <summary>Texte iCalendar : « \n » (saut de ligne), « \, », « \; » et « \\ ».</summary>
    internal static string Unescape(string s)
    {
        if (s.IndexOf('\\') < 0)
        {
            return s.Trim();
        }

        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                var next = s[++i];
                sb.Append(next is 'n' or 'N' ? '\n' : next);
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString().Trim();
    }

    // ------------------------------------------------------------------ Valeurs

    /// <summary>Identifiant de fuseau sans guillemets ni « / » initial (identifiant global).</summary>
    internal static string? NormalizeTzId(string? tzid)
    {
        var id = tzid?.Trim().Trim('"').TrimStart('/').Trim();
        return string.IsNullOrEmpty(id) ? null : id;
    }

    internal static bool TryParseDateTime(string value, Dictionary<string, string> parameters, out IcsDateTime result)
    {
        result = default;
        var v = value.Trim();
        var isDate = (parameters.TryGetValue("VALUE", out var kind) && kind.Equals("DATE", StringComparison.OrdinalIgnoreCase)) ||
                     (v.Length == 8 && v.All(char.IsAsciiDigit));
        if (isDate)
        {
            if (v.Length >= 8 && DateTime.TryParseExact(v[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                result = new IcsDateTime(date, true, false, null);
                return true;
            }

            return false;
        }

        var utc = v.EndsWith('Z') || v.EndsWith('z');
        var core = utc ? v[..^1] : v;
        if (!DateTime.TryParseExact(core, new[] { "yyyyMMdd'T'HHmmss", "yyyyMMdd'T'HHmm" }, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var dt))
        {
            return false;
        }

        parameters.TryGetValue("TZID", out var tzid);
        result = new IcsDateTime(dt, false, utc, utc ? null : NormalizeTzId(tzid));
        return true;
    }

    private static IEnumerable<IcsDateTime> ParseDateList(string value, Dictionary<string, string> parameters)
    {
        foreach (var item in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (TryParseDateTime(item, parameters, out var d))
            {
                yield return d;
            }
        }
    }

    /// <summary>Durée « P1W », « P2D », « PT1H30M », « -PT15M »…</summary>
    internal static TimeSpan? ParseDuration(string value)
    {
        var m = DurationRegex().Match(value.Trim().ToUpperInvariant());
        if (!m.Success)
        {
            return null;
        }

        int Part(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
        var span = new TimeSpan(Part(2) * 7 + Part(3), Part(4), Part(5), Part(6));
        return m.Groups[1].Value == "-" ? -span : span;
    }

    /// <summary>Décalage « +0100 », « -0500 » ou « +013000 ».</summary>
    internal static TimeSpan? ParseOffset(string value)
    {
        var v = value.Trim();
        if (v.Length is not (5 or 7) || v[0] is not ('+' or '-') || !v[1..].All(char.IsAsciiDigit))
        {
            return null;
        }

        var span = new TimeSpan(int.Parse(v[1..3], CultureInfo.InvariantCulture), int.Parse(v[3..5], CultureInfo.InvariantCulture),
            v.Length == 7 ? int.Parse(v[5..7], CultureInfo.InvariantCulture) : 0);
        return v[0] == '-' ? -span : span;
    }

    [GeneratedRegex(@"^([+-])?P(?:(\d+)W)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:(\d+)S)?)?$")]
    private static partial Regex DurationRegex();
}
