using System.Runtime.InteropServices;

namespace Haayaa.Native.Input;

/// <summary>
/// Dispositions de clavier installées : sert à refuser un raccourci Ctrl+Alt+touche qui doublerait un caractère tapé
/// avec AltGr (Windows traite AltGr comme Ctrl+Alt : un raccourci global Ctrl+Alt+E empêche de taper « € »).
/// </summary>
public static class KeyboardLayouts
{
    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;
    private const int VK_LSHIFT = 0xA0;
    private const int VK_LCONTROL = 0xA2;
    private const int VK_RMENU = 0xA5;
    private const uint MAPVK_VK_TO_VSC = 0;

    /// <summary>ToUnicodeEx sans toucher à l'état du clavier (touches mortes en attente) : Windows 10 1607 et suivants.</summary>
    private const uint DontChangeKeyboardState = 0x4;

    [DllImport("user32.dll")]
    private static extern int GetKeyboardLayoutList(int nBuff, [Out] IntPtr[]? lpList);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyEx(uint uCode, uint uMapType, IntPtr dwhkl);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint wVirtKey, uint wScanCode, byte[] lpKeyState, [Out] char[] pwszBuff, int cchBuff,
        uint wFlags, IntPtr dwhkl);

    /// <summary>
    /// Caractère que tape AltGr (avec Maj si <paramref name="shift"/>) et cette touche sur l'une des dispositions de
    /// clavier installées, ou null si aucune n'en produit (claviers sans AltGr, touche libre).
    /// </summary>
    public static string? AltGrCharacter(int virtualKey, bool shift)
    {
        try
        {
            var count = GetKeyboardLayoutList(0, null);
            if (count <= 0)
            {
                return null;
            }

            var layouts = new IntPtr[count];
            count = GetKeyboardLayoutList(count, layouts);

            var state = new byte[256];
            state[VK_CONTROL] = state[VK_LCONTROL] = 0x80;
            state[VK_MENU] = state[VK_RMENU] = 0x80;
            if (shift)
            {
                state[VK_SHIFT] = state[VK_LSHIFT] = 0x80;
            }

            var buffer = new char[8];
            for (var i = 0; i < count; i++)
            {
                var layout = layouts[i];
                var scanCode = MapVirtualKeyEx((uint)virtualKey, MAPVK_VK_TO_VSC, layout);
                var n = ToUnicodeEx((uint)virtualKey, scanCode, state, buffer, buffer.Length, DontChangeKeyboardState, layout);

                // n < 0 : touche morte (accent à composer), n > 0 : caractères tapés.
                var length = n < 0 ? 1 : Math.Min(n, buffer.Length);
                if (n != 0 && length > 0)
                {
                    var text = new string(buffer, 0, length);
                    if (!text.Any(char.IsControl) && !string.IsNullOrWhiteSpace(text))
                    {
                        return text;
                    }
                }
            }
        }
        catch (Exception)
        {
            // Vérification de confort : en cas d'échec, le raccourci est accepté comme avant.
        }

        return null;
    }
}
