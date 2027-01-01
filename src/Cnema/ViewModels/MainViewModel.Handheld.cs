using Avalonia.Threading;
using Cnema.Services;

namespace Cnema.ViewModels;

/// <summary>
/// Savefile Pocket on Windows uses this app's capture instead of a clipping service of its own: its gallery asks
/// over <see cref="HandheldLink"/>, and its controller buttons and shortcuts are listened for here, because this
/// is the program that keeps running while a game is played. Until Pocket connects, none of this does anything.
/// </summary>
public sealed partial class MainViewModel
{
    private HandheldLink? _handheld;
    private HandheldPads? _pads;
    private readonly GlobalHotkey?[] _handheldKeys = new GlobalHotkey?[2];
    private readonly List<string> _handheldRefused = new();
    private DispatcherTimer? _powerTimer, _holdTimer;
    private bool _handheldHeld, _takingShot;
    private string _handheldLast = "", _handheldKeysNow = "";
    private int _handheldSaves;
    private readonly Dictionary<string, HandheldMark> _pendingMarks = new(StringComparer.OrdinalIgnoreCase);

    private HandheldSettings Handheld => _settings.Current.Handheld;

    /// <summary>Raised when Pocket asks for Savefile's own window.</summary>
    public event Action? HandheldShowWanted;

    /// <param name="pipeForTests">Tests listen on a pipe of their own.</param>
    public void StartHandheldLink(string? pipeForTests = null)
    {
        if (_handheld is not null) return;
        _handheld = new HandheldLink(AnswerHandheldAsync, pipeForTests);
        _handheld.Listen();
        ApplyHandheld();
    }

    private async Task<HandheldReply> AnswerHandheldAsync(HandheldRequest r) =>
        await Dispatcher.UIThread.InvokeAsync(() => HandheldCommandAsync(r));

    private async Task<HandheldReply> HandheldCommandAsync(HandheldRequest r)
    {
        if (r.Cmd == "configure") return await ConfigureHandheldAsync(r);
        if (r.Cmd == "forget") // Pocket is being uninstalled: its buttons stop here too
        {
            _settings.Current.Handheld = new HandheldSettings();
            _settings.Save();
            ApplyHandheld();
            return HandheldStatus("ok");
        }
        if (r.Cmd is "status" or "library") return HandheldStatus(library: r.Cmd == "library");
        if (!Handheld.Allow) return HandheldStatus("Savefile Pocket is switched off in Savefile, under Settings › Clipping.");
        switch (r.Cmd)
        {
            case "clip": return HandheldStatus(await HandheldClipAsync());
            case "screenshot": return HandheldStatus(await HandheldShotAsync());
            case "hold": HoldHandheld(true); return HandheldStatus("ok");
            case "release": HoldHandheld(false); return HandheldStatus("ok");
            case "mark": ApplyMarks(r.Marks); return HandheldStatus("ok");
            case "show": HandheldShowWanted?.Invoke(); return HandheldStatus("ok");
            default: return HandheldStatus($"This version of Savefile doesn't know \"{r.Cmd}\".");
        }
    }

    private HandheldReply HandheldStatus(string result = "", bool library = false)
    {
        var c = _settings.Current.Clip;
        var clipsFolder = new FolderViewModel(c.ResolvedFolder);
        return new HandheldReply
        {
            Version = UpdateService.CurrentText,
            Exe = Environment.ProcessPath ?? "",
            Pid = Environment.ProcessId,
            Allowed = Handheld.Allow,
            State = Clips.State switch
            {
                ClipState.Recording => "recording", ClipState.Starting => "starting", ClipState.Error => "error", _ => "off",
            },
            Error = Clips.State == ClipState.Error ? Clips.Error ?? "" : "",
            Detail = Clips.State == ClipState.Error ? Clips.ErrorDetail ?? "" : ClipNotes,
            Recorder = string.Join(" · ", new[] { Clips.CaptureMode, Clips.Encoder }.Where(x => !string.IsNullOrEmpty(x))),
            Game = PlatformShell.FrontmostAppName() ?? "",
            LastFile = _handheldLast,
            Result = result,
            ClipsSaved = _handheldSaves,
            Pads = _pads?.Connected ?? 0,
            RefusedKeys = _handheldRefused.ToList(),
            Session = IsSession,
            ClipsDir = c.ResolvedFolder,
            ShotsDir = Handheld.ResolvedShotsDir,
            Clipping = c.Enabled,
            Seconds = c.Seconds,
            Fps = c.Fps,
            Height = c.Height,
            BitrateMbps = c.BitrateMbps,
            Codec = c.Codec,
            GameSound = HandheldLink.HasGameSound(c),
            Microphone = HandheldLink.MicrophoneOf(c) is not null,
            SeparateTracks = c.SeparateTracks,
            SaveSound = c.Sound,
            SaveSoundStyle = c.SoundStyle,
            Marks = !library ? null : _items.Values.Select(v => v.Entry)
                .Where(e => clipsFolder.Contains(e.Path))
                .Select(e => new HandheldMark { Path = e.Path, Favourite = e.Favorite, Title = e.Title ?? "" }).ToList(),
        };
    }

    private async Task<HandheldReply> ConfigureHandheldAsync(HandheldRequest r)
    {
        var h = Handheld;
        h.Linked = true;
        if (r.ClipPad is not null) h.ClipPad = r.ClipPad;
        if (r.ShotPad is not null) h.ShotPad = r.ShotPad;
        if (r.ClipKeys is not null) h.ClipKeys = r.ClipKeys;
        if (r.ShotKeys is not null) h.ShotKeys = r.ShotKeys;
        if (r.Rumble is { } rumble) h.Rumble = rumble;
        if (r.BatterySaver is { } saver) h.BatterySaver = saver;
        if (r.ShotsDir is not null) h.ShotsDir = r.ShotsDir;

        var result = "ok";
        var changed = false;
        if (h.Allow)
        {
            var clip = _settings.Current.Clip;
            changed = HandheldLink.ApplyTo(clip, r);
            if (r.Clipping == true && !Features.Clipping)
            {
                Features.Clipping = true;
                RaiseFeatures();
            }
            if (r.Microphone is { } mic && mic != (HandheldLink.MicrophoneOf(clip) is not null))
            {
                var system = HandheldLink.HasGameSound(clip) ? CaptureProbe.SystemAudio : null;
                if (!mic)
                {
                    h.Microphone = HandheldLink.MicrophoneOf(clip);
                    HandheldLink.SetAudio(clip, system, null);
                    changed = true;
                }
                else if (HandheldLink.PickMicrophone((await CaptureProbe.ListDevicesAsync()).Audio, h.Microphone) is { } device)
                {
                    HandheldLink.SetAudio(clip, system, device);
                    changed = true;
                }
                else result = "Windows doesn't show a microphone.";
            }
        }
        else result = "Savefile Pocket is switched off in Savefile, under Settings › Clipping.";
        _settings.Save();
        if (changed)
        {
            Log.Info("Clipping settings changed from Savefile Pocket");
            await ApplyClipSettingsAsync();
        }
        else ApplyHandheld();
        return HandheldStatus(result);
    }

    /// <summary>Brings the buttons, shortcuts and the battery watch in line with the settings.</summary>
    private void ApplyHandheld()
    {
        if (_handheld is null) return;
        var h = Handheld;
        var keys = OperatingSystem.IsWindows() && h.Active && !_handheldHeld ? h.ClipKeys + "|" + h.ShotKeys : "";
        // A shortcut another app had may be free by now, so refused ones are tried again.
        if (keys != _handheldKeysNow || _handheldRefused.Count > 0)
        {
            _handheldKeysNow = keys;
            for (var i = 0; i < _handheldKeys.Length; i++)
            {
                _handheldKeys[i]?.Dispose();
                _handheldKeys[i] = null;
            }
            _handheldRefused.Clear();
            if (keys.Length > 0)
            {
                RegisterHandheldKey(0, h.ClipKeys, () => _ = HandheldClipAsync());
                RegisterHandheldKey(1, h.ShotKeys, () => _ = HandheldShotAsync());
            }
        }

        _pads ??= new HandheldPads(() => Dispatcher.UIThread.Post(() => _ = HandheldClipAsync()),
            () => Dispatcher.UIThread.Post(() => _ = HandheldShotAsync()));
        _pads.Paused = _handheldHeld;
        // A combo that's also set here (Settings, Clipping, Controller) already does this: once per press is enough.
        _pads.Set(h.Active && !OwnsCombo(h.ClipPad) ? h.ClipPad : Array.Empty<string>(),
            h.Active && !OwnsCombo(h.ShotPad) ? h.ShotPad : Array.Empty<string>());

        if (h is { Active: true, BatterySaver: true })
        {
            if (_powerTimer is null)
            {
                _powerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
                _powerTimer.Tick += (_, _) => CheckPower();
            }
            _powerTimer.Start();
        }
        else _powerTimer?.Stop();
        CheckPower();
    }

    private void RegisterHandheldKey(int slot, string combo, Action pressed)
    {
        if (string.IsNullOrWhiteSpace(combo)) return;
        if (HandheldKeys.Parse(combo) is { } k)
        {
            // Savefile's own clip shortcut already does this.
            var c = _settings.Current.Clip;
            if (slot == 0 && c.Enabled && k == HandheldKeys.Parse(OwnShortcut(c))) return;
            if (slot == 1 && Features.Screenshots && k == HandheldKeys.Parse(OwnShortcut(Shots))) return;
            var hotkey = new GlobalHotkey(() => Dispatcher.UIThread.Post(pressed));
            if (hotkey.RegisterVirtualKey(k.Ctrl, k.Alt, k.Shift, k.Win, k.Key))
            {
                _handheldKeys[slot] = hotkey;
                return;
            }
            hotkey.Dispose();
        }
        _handheldRefused.Add(combo);
    }

    private static string OwnShortcut(ClipSettings c) =>
        (c.HotkeyCtrl ? "ctrl+" : "") + (c.HotkeyAlt ? "alt+" : "") + (c.HotkeyShift ? "shift+" : "") + (c.HotkeyMeta ? "super+" : "") + c.HotkeyKey;

    private static string OwnShortcut(ScreenshotSettings s) =>
        (s.Ctrl ? "ctrl+" : "") + (s.Alt ? "alt+" : "") + (s.Shift ? "shift+" : "") + (s.Meta ? "super+" : "") + s.Key;

    private void CheckPower()
    {
        var lighter = Handheld is { Active: true, BatterySaver: true } && BatteryPower.OnBattery;
        // A session is one long recording: it finishes at the quality it began with.
        if (lighter == FfmpegCapture.Lighter || IsSession) return;
        FfmpegCapture.Lighter = lighter;
        Log.Info(lighter ? "On battery: recording lighter" : "Recording at full quality");
        if (_settings.Current.Clip.Enabled) _ = Clips.ApplyAsync();
    }

    /// <summary>
    /// Pocket is recording a new button combo: the old ones stay quiet. Lets go by itself after a minute, in
    /// case Pocket goes away without saying so.
    /// </summary>
    private void HoldHandheld(bool hold)
    {
        _holdTimer?.Stop();
        if (hold)
        {
            _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _holdTimer.Tick += (_, _) => HoldHandheld(false);
            _holdTimer.Start();
        }
        if (_handheldHeld == hold) return;
        _handheldHeld = hold;
        ApplyHandheld();
    }

    private async Task<string> HandheldClipAsync()
    {
        if (!IsClipRecording)
        {
            // With clipping switched off the button does nothing, as on the Linux handhelds.
            if (_settings.Current.Clip.Enabled) RumbleHandheld(3);
            return _settings.Current.Clip.Enabled ? "Savefile isn't recording yet." : "Clipping is off.";
        }
        var session = IsSession;
        if (await SaveClipCoreAsync(null))
        {
            if (session) RumbleHandheld(1); // a bookmark; a clip rumbles when it's saved
            else _handheldLast = Clips.LastClip?.Path ?? _handheldLast;
            return "ok";
        }
        RumbleHandheld(3);
        return "The clip could not be saved.";
    }

    private async Task<string> HandheldShotAsync()
    {
        if (_takingShot) return "Still busy with the last screenshot.";
        _takingShot = true;
        try
        {
            var game = PlatformShell.FrontmostAppName();
            var path = await WindowsScreenshot.TakeAsync(Handheld.ResolvedShotsDir, game);
            _handheldLast = path;
            if (_settings.Current.Clip.Sound) PlatformShell.PlayShotSound();
            RumbleHandheld(1);
            Log.Info($"Screenshot saved: {path}");
            OnShotSaved(path);
            return "ok";
        }
        catch (Exception ex)
        {
            Log.Warn($"Screenshot failed: {ex.Message}");
            RumbleHandheld(3);
            return ex.Message;
        }
        finally
        {
            _takingShot = false;
        }
    }

    private void RumbleHandheld(int pulses)
    {
        if (Handheld is { Active: true, Rumble: true }) _ = Task.Run(() => HandheldPads.RumbleAsync(pulses));
    }

    /// <summary>Every saved clip, whichever hotkey or button it came from.</summary>
    private void OnHandheldClipSaved(string path)
    {
        _handheldLast = path;
        _handheldSaves++;
        if (PadsOn) Rumble(2); else RumbleHandheld(2);
    }

    /// <summary>Stars and titles given in Pocket, so the storage limits here never remove a favourite from there.</summary>
    private void ApplyMarks(List<HandheldMark>? marks)
    {
        if (marks is not { Count: > 0 }) return;
        var touched = false;
        foreach (var m in marks.Where(m => m.Path.Length > 0))
        {
            if (_items.TryGetValue(m.Path, out var item))
            {
                ApplyMark(item.Entry, m);
                item.RefreshAll();
                touched = true;
            }
            else _pendingMarks[m.Path] = m; // saved a moment ago: the next scan finds it
        }
        if (!touched) return;
        _library.SaveCache();
        if (ActiveNav?.Kind == NavKind.Favorites) RefreshView(); else UpdateCounts();
    }

    private static void ApplyMark(Models.VideoEntry entry, HandheldMark m)
    {
        if (m.Favourite is { } star) entry.Favorite = star;
        if (m.Title is { } title && title.Trim() != (entry.Title ?? ""))
        {
            entry.Title = title.Trim();
            entry.TitleAuto = false;
        }
    }

    private void DisposeHandheld()
    {
        _handheld?.Dispose();
        _pads?.Dispose();
        foreach (var k in _handheldKeys) k?.Dispose();
        _powerTimer?.Stop();
        _holdTimer?.Stop();
    }
}
