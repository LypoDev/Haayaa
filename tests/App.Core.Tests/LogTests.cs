using System.Text;
using Haayaa.Core.Diagnostics;

namespace Haayaa.Core.Tests;

/// <summary>Le journal est un état global : ses tests ne tournent pas en parallèle des autres.</summary>
[CollectionDefinition("Journal", DisableParallelization = true)]
public class JournalCollection
{
}

[Collection("Journal")]
public class LogTests
{
    [Fact]
    public void LinesWrittenByAnotherProcess_AreNotOverwritten()
    {
        using var dir = new TempDir();
        Log.Initialize(dir.Path);
        string file;
        try
        {
            file = Log.CurrentFile!;
            Log.Info("ligne A");

            // Un autre processus (ex. « Haayaa --restore-taskbar ») ajoute une ligne au même fichier.
            using (var other = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            using (var writer = new StreamWriter(other, new UTF8Encoding(false)))
            {
                writer.WriteLine("ligne B écrite par un autre processus");
            }

            Log.Info("ligne C");
        }
        finally
        {
            Log.Shutdown();
        }

        var text = File.ReadAllText(file, Encoding.UTF8);
        var a = text.IndexOf("ligne A", StringComparison.Ordinal);
        var b = text.IndexOf("ligne B écrite par un autre processus", StringComparison.Ordinal);
        var c = text.IndexOf("ligne C", StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a && c > b, text);
    }
}
