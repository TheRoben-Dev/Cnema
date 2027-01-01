namespace Cnema.Services;

/// <summary>Something that hears controllers on one system: <see cref="EvdevPads"/> or <see cref="SdlPads"/>.</summary>
public interface IPadBackend : IDisposable
{
    /// <summary>Controllers it's listening to.</summary>
    int Pads { get; }
    /// <summary>Of those, the ones whose back buttons are read from the controller's own reports.</summary>
    int BackButtonDevices { get; }
    bool WantBackButtons { get; set; }
    /// <summary>Why it can't listen at all, or null.</summary>
    string? Problem { get; }
    void Rumble(int pulses);
}

/// <summary>
/// The one place controllers are listened to. Nothing runs until someone asks (the clip and screenshot combos
/// when they're switched on, or Settings while a combo is being picked), and it stops again with the last one.
/// It only listens: the game gets every press as usual.
/// </summary>
public static class PadHub
{
    private sealed class Listener : IDisposable
    {
        public required Action<int, bool> OnButton;
        public required bool BackButtons;
        public void Dispose() => Remove(this);
    }

    private static readonly object Gate = new();
    private static volatile Listener[] _listeners = Array.Empty<Listener>();
    private static IPadBackend? _backend;
    private static IDisposable? _awake;

    /// <summary>Tests put a made-up controller here.</summary>
    internal static Func<Action<int, bool>, IPadBackend>? BackendForTests { get; set; }

    /// <summary>A combo is being picked in Settings: the ones in use stay quiet.</summary>
    public static volatile bool Picking;

    public static int Pads => _backend?.Pads ?? 0;
    public static int BackButtonDevices => _backend?.BackButtonDevices ?? 0;
    public static string? Problem => _backend?.Problem;

    /// <param name="onButton">(button code, pressed), on a background thread.</param>
    public static IDisposable Listen(Action<int, bool> onButton, bool backButtons)
    {
        var l = new Listener { OnButton = onButton, BackButtons = backButtons };
        lock (Gate)
        {
            _listeners = _listeners.Append(l).ToArray();
            if (_backend is null)
            {
                // Behind a game, macOS would nap Savefile and the presses would come seconds late.
                _awake = PlatformShell.StayAwake("controller buttons");
                _backend = BackendForTests?.Invoke(Heard) ?? (OperatingSystem.IsLinux() ? new EvdevPads(Heard) : new SdlPads(Heard));
            }
            _backend.WantBackButtons = _listeners.Any(x => x.BackButtons);
        }
        return l;
    }

    private static void Remove(Listener l)
    {
        lock (Gate)
        {
            _listeners = _listeners.Where(x => !ReferenceEquals(x, l)).ToArray();
            if (_backend is null) return;
            if (_listeners.Length > 0)
            {
                _backend.WantBackButtons = _listeners.Any(x => x.BackButtons);
                return;
            }
            _backend.Dispose();
            _backend = null;
            _awake?.Dispose();
            _awake = null;
        }
    }

    private static void Heard(int code, bool pressed)
    {
        foreach (var l in _listeners)
        {
            try { l.OnButton(code, pressed); }
            catch (Exception ex) { Log.Warn($"Controller button: {ex.Message}"); }
        }
    }

    public static void Rumble(int pulses)
    {
        lock (Gate) _backend?.Rumble(pulses);
    }
}
