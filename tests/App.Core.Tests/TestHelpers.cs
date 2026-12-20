using System.Text.Json;
using Haayaa.Core.IO;
using Haayaa.Core.Widgets;

namespace Haayaa.Core.Tests;

/// <summary>Dossier temporaire supprimé à la fin du test.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "haayaa-tests", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Un fichier encore ouvert ne doit pas faire échouer le test.
        }
    }
}

internal static class TestData
{
    /// <summary>Racine du dépôt (dossier contenant Haayaa.sln).</summary>
    public static string RepoRoot { get; } = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Haayaa.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Haayaa.sln introuvable au-dessus du dossier des tests.");
    }

    /// <summary>Manifeste valide minimal.</summary>
    public static WidgetManifest Manifest(Action<WidgetManifest>? change = null)
    {
        var m = new WidgetManifest
        {
            Id = "test.widget",
            Name = "Widget de test",
            Version = "1.0.0",
            DefaultSize = new WidgetSize(300, 200),
        };
        change?.Invoke(m);
        return m;
    }

    /// <summary>Crée un dossier de widget (manifest.json + index.html + fichiers supplémentaires).</summary>
    public static string WriteWidget(string folder, WidgetManifest manifest, params (string Path, string Content)[] files)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), JsonSerializer.Serialize(manifest, JsonDefaults.Files));
        File.WriteAllText(Path.Combine(folder, "index.html"), "<!DOCTYPE html><title>test</title>");
        foreach (var (path, content) in files)
        {
            var full = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        return folder;
    }
}
