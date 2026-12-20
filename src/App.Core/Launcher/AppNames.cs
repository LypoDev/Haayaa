using System.Globalization;
using System.Text;

namespace Haayaa.Core.Launcher;

/// <summary>Règles du lanceur sur les noms d'applications : filtrage, lettre d'index, recherche sans accents.</summary>
public static class AppNames
{
    private static readonly string[] s_documentExtensions =
    {
        ".txt", ".pdf", ".chm", ".hlp", ".htm", ".html", ".url", ".rtf", ".doc", ".docx", ".md", ".log", ".ini", ".xml", ".website",
    };

    private static readonly string[] s_uninstallWords = { "uninstall", "désinstall", "desinstall" };

    /// <summary>
    /// Vrai pour une application, faux pour un désinstalleur, une page web ou un document (aide, « lisez-moi ») :
    /// la liste « Toutes les applications » de Windows ne les met pas en avant non plus.
    /// </summary>
    public static bool IsApplication(string? id, string? name, string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        if (s_uninstallWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        foreach (var value in new[] { id, targetPath })
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                s_documentExtensions.Any(e => value.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            var file = value[(value.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
            if (file.StartsWith("unins", StringComparison.OrdinalIgnoreCase) && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return false; // désinstalleurs Inno Setup (unins000.exe)
            }
        }

        return true;
    }

    /// <summary>Lettre sous laquelle ranger une application : « A » à « Z » (accents ignorés), « # » sinon.</summary>
    public static string IndexLetter(string? name)
    {
        var folded = Fold(name).TrimStart();
        if (folded.Length > 0 && folded[0] is >= 'a' and <= 'z')
        {
            return char.ToUpperInvariant(folded[0]).ToString();
        }

        return "#";
    }

    /// <summary>
    /// Pertinence d'un nom pour une recherche (casse et accents ignorés) : -1 si le nom ne correspond pas ;
    /// sinon, plus la valeur est grande, meilleur est le résultat (début du nom, début d'un mot, contenu).
    /// Chaque mot de la recherche doit se retrouver dans le nom.
    /// </summary>
    public static int MatchScore(string? name, string? query)
    {
        var words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return 0;
        }

        var folded = Fold(name);
        var nameWords = folded.Split(new[] { ' ', '-', '_', '.', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
        var score = 0;
        foreach (var w in words)
        {
            if (folded.StartsWith(w, StringComparison.Ordinal))
            {
                score += 3;
            }
            else if (nameWords.Any(n => n.StartsWith(w, StringComparison.Ordinal)))
            {
                score += 2;
            }
            else if (folded.Contains(w, StringComparison.Ordinal))
            {
                score += 1;
            }
            else
            {
                return -1;
            }
        }

        // À égalité, les noms courts d'abord (« Paint » avant « Paint 3D »).
        return score * 100 + Math.Max(0, 99 - folded.Length);
    }

    /// <summary>Texte en minuscules, sans accents ni espaces superflus.</summary>
    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return string.Join(' ', sb.ToString().Normalize(NormalizationForm.FormC).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Replace("œ", "oe", StringComparison.Ordinal)
            .Replace("æ", "ae", StringComparison.Ordinal);
    }
}
