using System.Globalization;

namespace Haayaa.Core.Taskbar;

/// <summary>Rôle d'un processus Haayaa lancé pour garder la barre des tâches de Windows.</summary>
public enum TaskbarGuardRole
{
    /// <summary>Intermédiaire : lance le gardien puis se termine aussitôt (le gardien n'a ainsi plus de parent vivant).</summary>
    Launcher,

    /// <summary>Gardien : attend la fin de l'instance principale, et rétablit la barre des tâches si elle ne l'a pas fait.</summary>
    Guard,
}

/// <summary>
/// Arguments des processus gardiens : « --taskbar-guard-launch | --taskbar-guard &lt;pid&gt; &lt;création&gt;
/// [--data-dir &lt;dossier&gt;] ». L'heure de création (FILETIME) désigne l'instance principale sans ambiguïté, même si
/// Windows réattribue son numéro de processus.
/// </summary>
public sealed record TaskbarGuardCommand(TaskbarGuardRole Role, uint ParentId, long ParentCreationTime, string? DataDir)
{
    public const string LaunchArgument = "--taskbar-guard-launch";
    public const string GuardArgument = "--taskbar-guard";
    private const string DataDirArgument = "--data-dir";

    /// <summary>La même commande, pour un autre rôle.</summary>
    public TaskbarGuardCommand As(TaskbarGuardRole role) => this with { Role = role };

    public IReadOnlyList<string> ToArguments()
    {
        var args = new List<string>
        {
            Role == TaskbarGuardRole.Launcher ? LaunchArgument : GuardArgument,
            ParentId.ToString(CultureInfo.InvariantCulture),
            ParentCreationTime.ToString(CultureInfo.InvariantCulture),
        };

        if (!string.IsNullOrEmpty(DataDir))
        {
            args.Add(DataDirArgument);
            args.Add(DataDir);
        }

        return args;
    }

    /// <summary>Reconnaît les arguments d'un processus gardien ; null pour tout autre lancement.</summary>
    public static TaskbarGuardCommand? TryParse(IReadOnlyList<string> args)
    {
        if (args.Count is not (3 or 5))
        {
            return null;
        }

        TaskbarGuardRole role;
        switch (args[0])
        {
            case LaunchArgument:
                role = TaskbarGuardRole.Launcher;
                break;
            case GuardArgument:
                role = TaskbarGuardRole.Guard;
                break;
            default:
                return null;
        }

        if (!uint.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid == 0 ||
            !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var created) || created <= 0)
        {
            return null;
        }

        string? dataDir = null;
        if (args.Count == 5)
        {
            if (args[3] != DataDirArgument || string.IsNullOrWhiteSpace(args[4]))
            {
                return null;
            }

            dataDir = args[4];
        }

        return new TaskbarGuardCommand(role, pid, created, dataDir);
    }
}
