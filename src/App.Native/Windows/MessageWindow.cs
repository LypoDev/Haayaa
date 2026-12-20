using Haayaa.Core;
using Haayaa.Native.Interop;

namespace Haayaa.Native.Windows;

/// <summary>
/// Fenêtre de premier niveau invisible qui reçoit les messages diffusés par le système :
/// TaskbarCreated (redémarrage d'explorer.exe), WM_DISPLAYCHANGE, WM_SETTINGCHANGE, raccourcis globaux,
/// rappels de l'icône de notification et du crochet shell.
/// (Une fenêtre « message-only » ne recevrait pas les messages diffusés, d'où une vraie fenêtre jamais affichée.)
/// </summary>
public sealed class MessageWindow : NativeWindow
{
    public static readonly string ClassName = AppInfo.Name + ".MessageWindow";

    /// <summary>Message diffusé par l'Explorateur quand la barre des tâches est (re)créée.</summary>
    public static readonly uint WM_TASKBARCREATED = User32.RegisterWindowMessage("TaskbarCreated");

    /// <summary>Message privé envoyé par une seconde instance pour réveiller la première.</summary>
    public static readonly uint WM_ACTIVATE_INSTANCE = User32.RegisterWindowMessage(AppInfo.Name + ".ActivateInstance");

    /// <summary>Message privé demandant la fermeture normale de l'instance (envoyé par le programme de désinstallation).</summary>
    public static readonly uint WM_QUIT_INSTANCE = User32.RegisterWindowMessage(AppInfo.Name + ".QuitInstance");

    public MessageWindow()
    {
        CreateHandle(ClassName, AppInfo.Name, Win32.WS_POPUP, Win32.WS_EX_TOOLWINDOW, 0, 0, 0, 0, IntPtr.Zero);

        // Autorise ces messages même si l'application tourne avec un niveau d'intégrité supérieur à l'Explorateur.
        User32.ChangeWindowMessageFilterEx(Handle, WM_TASKBARCREATED, Win32.MSGFLT_ALLOW, IntPtr.Zero);
        User32.ChangeWindowMessageFilterEx(Handle, WM_ACTIVATE_INSTANCE, Win32.MSGFLT_ALLOW, IntPtr.Zero);
        User32.ChangeWindowMessageFilterEx(Handle, WM_QUIT_INSTANCE, Win32.MSGFLT_ALLOW, IntPtr.Zero);
    }

    /// <summary>La barre des tâches a été recréée (explorer.exe redémarré, ou changement de DPI).</summary>
    public event Action? TaskbarCreated;

    /// <summary>Configuration d'affichage modifiée (résolution, écrans ajoutés/retirés).</summary>
    public event Action? DisplayChanged;

    /// <summary>WM_SETTINGCHANGE : (wParam, nom de la zone modifiée).</summary>
    public event Action<uint, string?>? SettingChanged;

    /// <summary>Un raccourci global enregistré a été pressé (identifiant).</summary>
    public event Action<int>? HotKeyPressed;

    /// <summary>Une autre instance demande l'activation.</summary>
    public event Action? ActivationRequested;

    /// <summary>Fermeture normale demandée (désinstallation en cours).</summary>
    public event Action? QuitRequested;

    /// <summary>Le système reprend après une mise en veille.</summary>
    public event Action? ResumedFromSuspend;

    /// <summary>Le système se ferme (fermeture de session).</summary>
    public event Action? SessionEnding;

    /// <summary>
    /// Crochets supplémentaires (icône de notification, crochet shell…) : renvoyer true si le message est traité.
    /// </summary>
    public event Func<uint, IntPtr, IntPtr, bool>? MessageReceived;

    protected override IntPtr WndProc(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (MessageReceived is not null)
        {
            foreach (Func<uint, IntPtr, IntPtr, bool> handler in MessageReceived.GetInvocationList())
            {
                if (handler(msg, wParam, lParam))
                {
                    return IntPtr.Zero;
                }
            }
        }

        if (msg == WM_TASKBARCREATED && msg != 0)
        {
            TaskbarCreated?.Invoke();
            return IntPtr.Zero;
        }

        if (msg == WM_ACTIVATE_INSTANCE && msg != 0)
        {
            ActivationRequested?.Invoke();
            return IntPtr.Zero;
        }

        if (msg == WM_QUIT_INSTANCE && msg != 0)
        {
            QuitRequested?.Invoke();
            return IntPtr.Zero;
        }

        switch (msg)
        {
            case Win32.WM_DISPLAYCHANGE:
            case Win32.WM_DPICHANGED:
                DisplayChanged?.Invoke();
                break;

            case Win32.WM_DEVICECHANGE:
                // DBT_DEVNODES_CHANGED (0x0007) : un périphérique (écran) a pu être branché ou retiré.
                if ((long)wParam == 0x0007)
                {
                    DisplayChanged?.Invoke();
                }

                break;

            case Win32.WM_SETTINGCHANGE:
                string? area = null;
                if (lParam != IntPtr.Zero)
                {
                    try
                    {
                        area = System.Runtime.InteropServices.Marshal.PtrToStringUni(lParam);
                    }
                    catch
                    {
                        area = null;
                    }
                }

                SettingChanged?.Invoke((uint)(long)wParam, area);
                break;

            case Win32.WM_HOTKEY:
                HotKeyPressed?.Invoke((int)(long)wParam);
                return IntPtr.Zero;

            case Win32.WM_POWERBROADCAST:
                // PBT_APMRESUMEAUTOMATIC (0x12) / PBT_APMRESUMESUSPEND (0x7)
                if ((long)wParam == 0x12 || (long)wParam == 0x7)
                {
                    ResumedFromSuspend?.Invoke();
                }

                return new IntPtr(1);

            case Win32.WM_QUERYENDSESSION:
                return new IntPtr(1);

            case Win32.WM_ENDSESSION:
                if (wParam != IntPtr.Zero)
                {
                    SessionEnding?.Invoke();
                }

                return IntPtr.Zero;
        }

        return base.WndProc(msg, wParam, lParam);
    }
}
