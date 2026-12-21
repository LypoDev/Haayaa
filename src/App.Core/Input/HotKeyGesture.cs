using System.Globalization;

namespace Haayaa.Core.Input;

/// <summary>Modificateurs d'un raccourci global (mêmes valeurs que MOD_* de RegisterHotKey).</summary>
[Flags]
public enum HotKeyModifiers
{
    None = 0,
    Alt = 0x1,
    Control = 0x2,
    Shift = 0x4,
    Win = 0x8,
}

/// <summary>
/// Raccourci clavier global, par exemple « Win+Shift+E » : des modificateurs et une touche
/// (code de touche virtuelle Windows). Au moins Ctrl, Alt ou Win est exigé pour ne pas capturer
/// une touche ordinaire dans toutes les applications.
/// </summary>
public readonly record struct HotKeyGesture(HotKeyModifiers Modifiers, int VirtualKey)
{
    private static readonly Dictionary<string, int> s_namedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Espace"] = 0x20,
        ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["End"] = 0x23, ["Fin"] = 0x23, ["Home"] = 0x24,
        ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
        ["Insert"] = 0x2D, ["Inser"] = 0x2D, ["Delete"] = 0x2E, ["Suppr"] = 0x2E,
        ["Pause"] = 0x13, ["Tab"] = 0x09, ["Enter"] = 0x0D, ["Entrée"] = 0x0D, ["Backspace"] = 0x08,
        ["Multiply"] = 0x6A, ["Add"] = 0x6B, ["Subtract"] = 0x6D, ["Decimal"] = 0x6E, ["Divide"] = 0x6F,
        ["Plus"] = 0xBB, ["Comma"] = 0xBC, ["Minus"] = 0xBD, ["Period"] = 0xBE,
    };

    /// <summary>Raccourci invalide.</summary>
    public static HotKeyGesture None => default;

    public bool IsValid =>
        VirtualKey is > 0 and < 0xFF &&
        (Modifiers & (HotKeyModifiers.Control | HotKeyModifiers.Alt | HotKeyModifiers.Win)) != 0 &&
        !IsModifierKey(VirtualKey);

    /// <summary>Analyse « Ctrl+Alt+E », « Win+Shift+F2 »… (insensible à la casse, « Maj » et « Ctrl » acceptés).</summary>
    public static bool TryParse(string? text, out HotKeyGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return false;
        }

        var modifiers = HotKeyModifiers.None;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= HotKeyModifiers.Control;
                    break;
                case "alt":
                    modifiers |= HotKeyModifiers.Alt;
                    break;
                case "shift":
                case "maj":
                    modifiers |= HotKeyModifiers.Shift;
                    break;
                case "win":
                case "windows":
                    modifiers |= HotKeyModifiers.Win;
                    break;
                default:
                    return false;
            }
        }

        var vk = ParseKey(parts[^1]);
        if (vk == 0)
        {
            return false;
        }

        gesture = new HotKeyGesture(modifiers, vk);
        return gesture.IsValid;
    }

    /// <summary>Code de touche virtuelle d'un nom de touche (« E », « 7 », « F5 », « Space »…), 0 si inconnu.</summary>
    public static int ParseKey(string key)
    {
        if (key.Length == 1)
        {
            var c = char.ToUpperInvariant(key[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                return c;
            }
        }

        if (key.Length is 2 or 3 && (key[0] == 'F' || key[0] == 'f') &&
            int.TryParse(key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var f) && f is >= 1 and <= 24)
        {
            return 0x70 + f - 1;
        }

        if (key.StartsWith("NumPad", StringComparison.OrdinalIgnoreCase) && key.Length == 7 && char.IsDigit(key[6]))
        {
            return 0x60 + (key[6] - '0');
        }

        return s_namedKeys.TryGetValue(key, out var vk) ? vk : 0;
    }

    /// <summary>Nom affichable d'une touche virtuelle.</summary>
    public static string KeyName(int vk)
    {
        if (vk is >= 'A' and <= 'Z' or >= '0' and <= '9')
        {
            return ((char)vk).ToString();
        }

        if (vk is >= 0x70 and <= 0x87)
        {
            return "F" + (vk - 0x70 + 1).ToString(CultureInfo.InvariantCulture);
        }

        if (vk is >= 0x60 and <= 0x69)
        {
            return "NumPad" + (vk - 0x60).ToString(CultureInfo.InvariantCulture);
        }

        foreach (var (name, code) in s_namedKeys)
        {
            if (code == vk && name.All(ch => ch < 128))
            {
                return name;
            }
        }

        return "0x" + vk.ToString("X2", CultureInfo.InvariantCulture);
    }

    public static bool IsModifierKey(int vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or >= 0xA0 and <= 0xA5;

    /// <summary>
    /// Vrai si le raccourci se tape avec Ctrl+Alt sans Win : Windows traite AltGr comme Ctrl+Alt, et sur un clavier
    /// qui en a une (français, allemand…) un tel raccourci peut empêcher de taper un caractère (« € » avec AltGr+E).
    /// </summary>
    public bool UsesAltGr =>
        Modifiers.HasFlag(HotKeyModifiers.Control) && Modifiers.HasFlag(HotKeyModifiers.Alt) && !Modifiers.HasFlag(HotKeyModifiers.Win);

    /// <summary>Forme enregistrée dans les réglages (« Win+Shift+E »), dans l'ordre habituel de Windows.</summary>
    public override string ToString() => Format("Shift");

    /// <summary>Texte affiché à l'utilisateur (« Win+Maj+E »).</summary>
    public string ToDisplayString() => Format("Maj");

    private string Format(string shiftName)
    {
        if (VirtualKey == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>(5);
        if (Modifiers.HasFlag(HotKeyModifiers.Win))
        {
            parts.Add("Win");
        }

        if (Modifiers.HasFlag(HotKeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (Modifiers.HasFlag(HotKeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (Modifiers.HasFlag(HotKeyModifiers.Shift))
        {
            parts.Add(shiftName);
        }

        parts.Add(KeyName(VirtualKey));
        return string.Join("+", parts);
    }
}
