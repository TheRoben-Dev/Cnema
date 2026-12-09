using Godot;
using Pocket.Core;

namespace Pocket.App;

/// <summary>Plays one of the save jingles in the gallery (Settings, to hear them). In a game the clipping service plays it.</summary>
public static class SaveSound
{
    private static AudioStreamPlayer? _player;

    /// <summary>The folder with save-&lt;style&gt;.wav: next to the app in an install, in the repository when developing.</summary>
    public static string? Dir()
    {
        var exe = Path.GetDirectoryName(OS.GetExecutablePath()) ?? "";
        foreach (var d in new[] { OS.GetEnvironment("SAVEFILE_POCKET_SOUNDS"), Path.Combine(exe, "sounds"), ProjectSettings.GlobalizePath("res://../../sounds") })
        {
            if (!string.IsNullOrEmpty(d) && Directory.Exists(d))
            {
                return d;
            }
        }
        return null;
    }

    public static void Play(string style, int volume = 30)
    {
        if (Dir() is not { } dir)
        {
            return;
        }
        var file = Path.Combine(dir, $"save-{style}.wav");
        if (!File.Exists(file))
        {
            return;
        }
        try
        {
            var stream = AudioStreamWav.LoadFromFile(file);
            if (_player == null || !GodotObject.IsInstanceValid(_player))
            {
                _player = new AudioStreamPlayer();
                Main.Instance.AddChild(_player);
            }
            _player.VolumeLinear = (float)Pocket.Core.PocketSettings.SoundGain(volume);
            _player.Stream = stream;
            _player.Play();
        }
        catch (Exception e)
        {
            AppLog.Warn("save sound: " + e.Message);
        }
    }
}
