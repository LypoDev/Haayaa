using Haayaa.Core.Diagnostics;
using Haayaa.Core.Input;
using Haayaa.Native.Interop;
using Haayaa.Native.Windows;

namespace Haayaa.Host.Services;

/// <summary>Raccourcis clavier globaux (RegisterHotKey sur la fenêtre de messages).</summary>
public sealed class HotKeyService : IDisposable
{
    private readonly MessageWindow _window;
    private readonly Dictionary<int, (HotKeyGesture Gesture, Action Callback)> _registered = new();

    public HotKeyService(MessageWindow window)
    {
        _window = window;
        _window.HotKeyPressed += OnHotKey;
    }

    /// <summary>Enregistre (ou remplace) le raccourci <paramref name="id"/>. Renvoie false s'il est déjà pris.</summary>
    public bool Register(int id, HotKeyGesture gesture, Action callback, out string? error)
    {
        Unregister(id);
        error = null;
        if (!gesture.IsValid)
        {
            error = "Raccourci invalide : il faut Ctrl, Alt ou Win et une touche.";
            return false;
        }

        var modifiers = (uint)gesture.Modifiers | Win32.MOD_NOREPEAT;
        if (!User32.RegisterHotKey(_window.Handle, id, modifiers, (uint)gesture.VirtualKey))
        {
            var code = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            error = code == 1409 // ERROR_HOTKEY_ALREADY_REGISTERED
                ? $"Le raccourci {gesture.ToDisplayString()} est déjà utilisé par une autre application."
                : $"Impossible d'enregistrer le raccourci {gesture.ToDisplayString()} (erreur {code}).";
            Log.Warn("[raccourci] " + error);
            return false;
        }

        _registered[id] = (gesture, callback);
        Log.Info($"[raccourci] {gesture} enregistré");
        return true;
    }

    public void Unregister(int id)
    {
        if (_registered.Remove(id))
        {
            User32.UnregisterHotKey(_window.Handle, id);
        }
    }

    /// <summary>Vrai si le raccourci est libre (essai d'enregistrement temporaire).</summary>
    public bool IsAvailable(HotKeyGesture gesture, int ignoreId)
    {
        if (_registered.TryGetValue(ignoreId, out var mine) && mine.Gesture == gesture)
        {
            return true;
        }

        const int probeId = 0xBFFE;
        var ok = User32.RegisterHotKey(_window.Handle, probeId, (uint)gesture.Modifiers | Win32.MOD_NOREPEAT, (uint)gesture.VirtualKey);
        if (ok)
        {
            User32.UnregisterHotKey(_window.Handle, probeId);
        }

        return ok;
    }

    private void OnHotKey(int id)
    {
        if (_registered.TryGetValue(id, out var entry))
        {
            try
            {
                entry.Callback();
            }
            catch (Exception ex)
            {
                Log.Error($"[raccourci] erreur pour {entry.Gesture}", ex);
            }
        }
    }

    public void Dispose()
    {
        foreach (var id in _registered.Keys.ToList())
        {
            Unregister(id);
        }

        _window.HotKeyPressed -= OnHotKey;
    }
}
