using System.Text;

namespace Haayaa.Core.Diagnostics;

public enum LogLevel
{
    Debug,
    Info,
    Warn,
    Error,
}

/// <summary>
/// Journal minimaliste et thread-safe : un fichier par jour dans %LOCALAPPDATA%\Haayaa\logs,
/// conservé <c>keepDays</c> jours. Écrit aussi sur la sortie de débogage.
/// </summary>
public static class Log
{
    private static readonly object s_lock = new();
    private static FileStream? s_stream;
    private static StreamWriter? s_writer;
    private static string? s_directory;
    private static DateTime s_day;

    public static LogLevel MinimumLevel { get; set; } = LogLevel.Debug;

    /// <summary>Fichier journal courant (null tant que le journal n'est pas initialisé).</summary>
    public static string? CurrentFile { get; private set; }

    /// <summary>Initialise le journal dans le dossier indiqué et supprime les anciens fichiers.</summary>
    public static void Initialize(string directory, int keepDays = 7)
    {
        lock (s_lock)
        {
            s_directory = directory;
            Directory.CreateDirectory(directory);
            OpenWriter();
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.log"))
            {
                if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-keepDays))
                {
                    File.Delete(file);
                }
            }
        }
        catch
        {
            // Le nettoyage n'est pas critique.
        }
    }

    public static void Debug(string message) => Write(LogLevel.Debug, message, null);

    public static void Info(string message) => Write(LogLevel.Info, message, null);

    public static void Warn(string message, Exception? ex = null) => Write(LogLevel.Warn, message, ex);

    public static void Error(string message, Exception? ex = null) => Write(LogLevel.Error, message, ex);

    /// <summary>Vide et ferme le fichier journal.</summary>
    public static void Shutdown()
    {
        lock (s_lock)
        {
            try
            {
                s_writer?.Flush();
                s_writer?.Dispose();
            }
            catch
            {
                // Ignoré à la fermeture.
            }

            s_writer = null;
            s_stream = null;
        }
    }

    private static void Write(LogLevel level, string message, Exception? ex)
    {
        if (level < MinimumLevel)
        {
            return;
        }

        var sb = new StringBuilder(128);
        sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
        sb.Append(level switch
        {
            LogLevel.Debug => " [DBG] ",
            LogLevel.Info => " [INF] ",
            LogLevel.Warn => " [WRN] ",
            _ => " [ERR] ",
        });
        sb.Append('[').Append(Environment.CurrentManagedThreadId.ToString("00")).Append("] ");
        sb.Append(message);
        if (ex is not null)
        {
            sb.AppendLine();
            sb.Append("    ").Append(ex.ToString().Replace("\n", "\n    "));
        }

        var line = sb.ToString();
        System.Diagnostics.Debug.WriteLine(line);

        lock (s_lock)
        {
            try
            {
                if (s_directory is not null && DateTime.Now.Date != s_day)
                {
                    OpenWriter();
                }

                if (s_writer is not null && s_stream is not null)
                {
                    // Plusieurs processus peuvent écrire dans ce fichier (« --restore-taskbar » pendant qu'une instance
                    // tourne, seconde instance…) : chacun se place à la fin avant d'écrire, sinon l'un écraserait les
                    // lignes de l'autre (constaté en conditions réelles).
                    s_stream.Seek(0, SeekOrigin.End);
                    s_writer.WriteLine(line);
                }
            }
            catch
            {
                // Le journal ne doit jamais faire échouer l'application.
            }
        }
    }

    private static void OpenWriter()
    {
        try
        {
            s_writer?.Dispose();
        }
        catch
        {
            // Ignoré.
        }

        s_day = DateTime.Now.Date;
        CurrentFile = Path.Combine(s_directory!, $"haayaa-{s_day:yyyyMMdd}.log");
        s_stream = new FileStream(CurrentFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        s_writer = new StreamWriter(s_stream, new UTF8Encoding(false)) { AutoFlush = true };
    }
}
