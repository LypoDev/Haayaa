using Haayaa.Core;
using Haayaa.Native.Interop;
using Haayaa.Native.Windows;

namespace Haayaa.Host;

/// <summary>Garantit une seule instance par session Windows ; une seconde instance réveille la première.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;

    public SingleInstance()
    {
        _mutex = new Mutex(true, $@"Local\{AppInfo.Name}.SingleInstance", out var created);
        IsFirstInstance = created;
    }

    public bool IsFirstInstance { get; }

    /// <summary>Envoie un message à la fenêtre de messages de la première instance (elle ouvre ses réglages).</summary>
    public void SignalFirstInstance()
    {
        var hwnd = User32.FindWindow(MessageWindow.ClassName, null);
        if (hwnd != IntPtr.Zero)
        {
            User32.GetWindowThreadProcessId(hwnd, out var pid);
            User32.AllowSetForegroundWindow(pid);
            User32.PostMessage(hwnd, MessageWindow.WM_ACTIVATE_INSTANCE, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public void Dispose()
    {
        if (IsFirstInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }
        }

        _mutex.Dispose();
    }
}
