using System.Text;

namespace Haayaa.Core.IO;

/// <summary>
/// Écriture « atomique » de fichiers : on écrit dans un fichier temporaire puis on remplace l'original,
/// en conservant une copie .bak. Évite les fichiers tronqués en cas de coupure ou de plantage.
/// </summary>
public static class AtomicFile
{
    private static readonly UTF8Encoding s_utf8 = new(false);

    public static void WriteAllText(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, s_utf8);

        if (File.Exists(path))
        {
            try
            {
                File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true);
                return;
            }
            catch (IOException)
            {
                // Certains systèmes de fichiers ne gèrent pas File.Replace : repli sur un simple déplacement.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Lit un fichier texte ; si absent ou illisible, tente la copie de secours .bak.</summary>
    public static string? ReadAllTextOrNull(string path)
    {
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            try
            {
                if (File.Exists(candidate))
                {
                    var text = File.ReadAllText(candidate, s_utf8);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        return text;
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return null;
    }
}
