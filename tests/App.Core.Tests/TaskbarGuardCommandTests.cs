using System.Runtime.InteropServices;
using Haayaa.Core.IO;
using Haayaa.Core.Taskbar;

namespace Haayaa.Core.Tests;

public class TaskbarGuardCommandTests
{
    [Fact]
    public void Arguments_RoundTrip_WithAndWithoutDataDir()
    {
        var plain = new TaskbarGuardCommand(TaskbarGuardRole.Launcher, 4242, 134_100_000_000_000_000, null);
        Assert.Equal(plain, TaskbarGuardCommand.TryParse(plain.ToArguments()));

        var isolated = new TaskbarGuardCommand(TaskbarGuardRole.Guard, 7, 1, @"C:\Temp\dossier avec espace\");
        Assert.Equal(isolated, TaskbarGuardCommand.TryParse(isolated.ToArguments()));
    }

    [Fact]
    public void Launcher_HandsTheSameParentToTheGuard()
    {
        var launcher = new TaskbarGuardCommand(TaskbarGuardRole.Launcher, 10, 20, "d");
        var guard = TaskbarGuardCommand.TryParse(launcher.As(TaskbarGuardRole.Guard).ToArguments());

        Assert.Equal(TaskbarGuardRole.Guard, guard?.Role);
        Assert.Equal((10u, 20L, "d"), (guard!.ParentId, guard.ParentCreationTime, guard.DataDir));
    }

    [Theory]
    [InlineData("--autostart")]
    [InlineData("--restore-taskbar")]
    [InlineData("--taskbar-guard")]
    [InlineData("--taskbar-guard", "12")]
    [InlineData("--taskbar-guard", "0", "5")]
    [InlineData("--taskbar-guard", "12", "-5")]
    [InlineData("--taskbar-guard", "abc", "5")]
    [InlineData("--taskbar-guard", "12", "5", "--data-dir")]
    [InlineData("--taskbar-guard", "12", "5", "--edit", "x")]
    [InlineData("--taskbar-guard", "12", "5", "--data-dir", " ")]
    [InlineData("--taskbar-guard-launcher", "12", "5")]
    public void OtherArguments_AreNotAGuard(params string[] args) => Assert.Null(TaskbarGuardCommand.TryParse(args));
}

public class CommandLineTests
{
    [Theory]
    [InlineData("simple", "simple")]
    [InlineData("", "\"\"")]
    [InlineData(@"C:\Program Files\Haayaa\Haayaa.exe", "\"C:\\Program Files\\Haayaa\\Haayaa.exe\"")]
    [InlineData(@"C:\dossier avec espace\", "\"C:\\dossier avec espace\\\\\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    [InlineData(@"fin\\", @"fin\\")]
    public void Quote_FollowsTheWindowsRules(string arg, string expected) => Assert.Equal(expected, CommandLine.Quote(arg));

    [Fact]
    public void Join_IsReadBackIdenticallyByWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string[] args =
        [
            "--taskbar-guard", "1234", "--data-dir", @"C:\Users\x\dossier avec espace\", "a\"b", "", @"fin\\",
            "tab\tici", "\\\"guillemets\\\"", "é à ç",
        ];

        Assert.Equal(args, SplitLikeWindows("programme " + CommandLine.Join(args)).Skip(1));
    }

    private static string[] SplitLikeWindows(string commandLine)
    {
        var argv = CommandLineToArgvW(commandLine, out var count);
        try
        {
            return Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!).ToArray();
        }
        finally
        {
            LocalFree(argv);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
