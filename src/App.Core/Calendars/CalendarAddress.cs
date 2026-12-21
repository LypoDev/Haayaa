namespace Haayaa.Core.Calendars;

/// <summary>Adresses d'abonnement aux agendas (lien iCal de Google Agenda, Outlook, Apple, d'un club…).</summary>
public static class CalendarAddress
{
    /// <summary>
    /// Adresse à télécharger : « webcal:// » devient « https:// » ; seules les adresses http(s) avec un nom d'hôte sont
    /// acceptées (null sinon).
    /// </summary>
    public static string? Normalize(string? address)
    {
        var text = address?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        foreach (var scheme in new[] { "webcals://", "webcal://" })
        {
            if (text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                text = "https://" + text[scheme.Length..];
                break;
            }
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            string.IsNullOrEmpty(uri.Host))
        {
            return null;
        }

        return uri.AbsoluteUri;
    }

    /// <summary>
    /// Nom d'hôte seul (« calendar.google.com ») : ce qu'on peut afficher ou journaliser d'une adresse dont le chemin
    /// contient souvent une clé secrète ou une adresse e-mail.
    /// </summary>
    public static string Host(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host) ? uri.Host : "adresse inconnue";

    /// <summary>Vrai si le texte ressemble à un agenda iCalendar (et pas, par exemple, à une page web).</summary>
    public static bool LooksLikeICalendar(string text) =>
        text.AsSpan(0, Math.Min(text.Length, 4096)).Contains("BEGIN:VCALENDAR".AsSpan(), StringComparison.OrdinalIgnoreCase);
}
