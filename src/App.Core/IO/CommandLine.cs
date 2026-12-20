using System.Text;

namespace Haayaa.Core.IO;

/// <summary>Ligne de commande Windows : arguments mis entre guillemets selon les règles de CommandLineToArgvW.</summary>
public static class CommandLine
{
    private static readonly char[] s_special = [' ', '\t', '\n', '\v', '"'];

    /// <summary>Assemble des arguments en une ligne de commande que le programme lancé relira à l'identique.</summary>
    public static string Join(IEnumerable<string> args) => string.Join(' ', args.Select(Quote));

    /// <summary>Met un argument entre guillemets si nécessaire (espaces, guillemets, argument vide).</summary>
    public static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(s_special) < 0)
        {
            return arg;
        }

        // Les barres obliques inverses ne sont doublées que devant un guillemet (y compris le guillemet final).
        var sb = new StringBuilder(arg.Length + 2).Append('"');
        var backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1).Append('"');
            }
            else
            {
                sb.Append('\\', backslashes).Append(c);
            }

            backslashes = 0;
        }

        return sb.Append('\\', backslashes * 2).Append('"').ToString();
    }
}
