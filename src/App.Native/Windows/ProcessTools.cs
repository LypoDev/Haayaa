using System.Runtime.InteropServices;
using Haayaa.Core.IO;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Windows;

/// <summary>Processus : lancement détaché, attente de fin, identification sûre par l'heure de création.</summary>
public static class ProcessTools
{
    private const uint SYNCHRONIZE = 0x00100000;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint INFINITE = 0xFFFFFFFF;
    private const uint CREATE_BREAKAWAY_FROM_JOB = 0x01000000;
    private const uint CREATE_DEFAULT_ERROR_MODE = 0x04000000;
    private const int ERROR_ACCESS_DENIED = 5;

    /// <summary>Heure de création (FILETIME, UTC) du processus courant.</summary>
    public static long CurrentCreationTime() => GetCreationTime(GetCurrentProcess());

    /// <summary>
    /// Lance un programme sans lui transmettre aucun handle (bInheritHandles = FALSE), hors de la tâche (job) du parent
    /// si celle-ci le permet, avec le dossier système comme dossier courant (aucun dossier de l'application n'est retenu).
    /// Renvoie l'identifiant du processus créé, ou 0 en cas d'échec.
    /// </summary>
    public static uint StartDetached(string exe, IEnumerable<string> args)
    {
        var commandLine = CommandLine.Join(new[] { exe }.Concat(args));
        var flags = CREATE_DEFAULT_ERROR_MODE | CREATE_BREAKAWAY_FROM_JOB;
        if (!TryCreate(exe, commandLine, flags, out var pid) && Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED)
        {
            // La tâche du parent interdit d'en sortir : le processus y reste.
            TryCreate(exe, commandLine, CREATE_DEFAULT_ERROR_MODE, out pid);
        }

        return pid;
    }

    /// <summary>
    /// Attend la fin du processus <paramref name="pid"/>, s'il existe encore et a bien été créé à
    /// <paramref name="creationTime"/>. <paramref name="onWaiting"/> est appelé juste avant l'attente.
    /// Renvoie son code de sortie, ou null s'il était introuvable (déjà terminé, numéro réattribué, accès refusé).
    /// </summary>
    public static uint? WaitForExit(uint pid, long creationTime, Action? onWaiting = null)
    {
        var h = Kernel32.OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            if (GetCreationTime(h) != creationTime)
            {
                return null;
            }

            onWaiting?.Invoke();
            WaitForSingleObject(h, INFINITE);
            return GetExitCodeProcess(h, out var code) ? code : null;
        }
        finally
        {
            Kernel32.CloseHandle(h);
        }
    }

    /// <summary>Attend au plus <paramref name="timeout"/> la fin du processus. Vrai s'il est terminé (ou introuvable).</summary>
    public static bool WaitForExit(uint pid, TimeSpan timeout)
    {
        var h = Kernel32.OpenProcess(SYNCHRONIZE, false, pid);
        if (h == IntPtr.Zero)
        {
            return true;
        }

        try
        {
            return WaitForSingleObject(h, (uint)timeout.TotalMilliseconds) == 0; // WAIT_OBJECT_0
        }
        finally
        {
            Kernel32.CloseHandle(h);
        }
    }

    /// <summary>Rend au système la mémoire physique du processus courant (processus qui ne fait plus qu'attendre).</summary>
    public static void TrimWorkingSet() => SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);

    private static long GetCreationTime(IntPtr process) =>
        GetProcessTimes(process, out var creation, out _, out _, out _) ? creation : 0;

    private static bool TryCreate(string exe, string commandLine, uint flags, out uint pid)
    {
        pid = 0;
        var startup = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        var buffer = (commandLine + '\0').ToCharArray(); // CreateProcessW peut modifier la ligne de commande
        if (!CreateProcess(exe, buffer, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero,
                Environment.SystemDirectory, ref startup, out var info))
        {
            return false;
        }

        Kernel32.CloseHandle(info.hThread);
        Kernel32.CloseHandle(info.hProcess);
        pid = info.dwProcessId;
        return true;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateProcessW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string lpApplicationName, char[] lpCommandLine, IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles, uint dwCreationFlags,
        IntPtr lpEnvironment, string lpCurrentDirectory, ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(IntPtr hProcess, out long lpCreationTime, out long lpExitTime,
        out long lpKernelTime, out long lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize);
}
