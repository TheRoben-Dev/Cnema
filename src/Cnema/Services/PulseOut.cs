using System.Runtime.InteropServices;
using LibVLCSharp.Shared;

namespace Cnema.Services;

/// <summary>
/// Linux: Savefile's own sound output for libVLC, used when the system's VLC has no PulseAudio plugin (Arch and
/// Fedora ship it as a separate package; without it every video plays silently). libVLC hands over the decoded
/// sound through its "amem" module and this writes it to PulseAudio, or PipeWire through pipewire-pulse, with
/// libpulse-simple, which every desktop with sound has.
/// </summary>
public static class PulseOut
{
    private const string Lib = "libpulse-simple.so.0";
    private const int PlaybackDirection = 1;   // PA_STREAM_PLAYBACK
    private const int SampleS16Le = 3;         // PA_SAMPLE_S16LE

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttr
    {
        public uint MaxLength, TLength, PreBuf, MinReq, FragSize;
    }

    [DllImport(Lib)]
    private static extern IntPtr pa_simple_new(string? server, string name, int dir, string? dev, string streamName,
        ref SampleSpec ss, IntPtr channelMap, ref BufferAttr attr, out int error);
    [DllImport(Lib)] private static extern int pa_simple_write(IntPtr s, IntPtr data, UIntPtr bytes, out int error);
    [DllImport(Lib)] private static extern int pa_simple_flush(IntPtr s, out int error);
    [DllImport(Lib)] private static extern void pa_simple_free(IntPtr s);

    private static bool? _available;

    /// <summary>Whether libpulse-simple can be loaded here (checked once).</summary>
    public static bool Available
    {
        get
        {
            if (_available is { } known) return known;
            var ok = false;
            if (OperatingSystem.IsLinux() && NativeLibrary.TryLoad(Lib, out var handle))
            {
                ok = true;
                NativeLibrary.Free(handle);
            }
            _available = ok;
            return ok;
        }
    }

    /// <summary>Set by <see cref="VlcBootstrap"/> when players should use this output.</summary>
    public static bool Enabled { get; set; }

    // The callbacks must outlive each player: libVLC calls them from its own threads.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MediaPlayer, Sink> Sinks = new();
    private static int _failedLogged;

    /// <summary>Routes a player's sound through Savefile's own output when <see cref="Enabled"/>; otherwise does nothing.</summary>
    public static void Attach(MediaPlayer player)
    {
        if (!Enabled) return;
        var sink = new Sink();
        Sinks.AddOrUpdate(player, sink);
        player.SetAudioFormatCallback(sink.SetupCb, sink.CleanupCb);
        player.SetAudioCallbacks(sink.PlayCb, null, null, sink.FlushCb, null);
        // No volume callback: libVLC then applies volume and mute in software, so Volume/Mute keep working.
        // libVLC hands each block over when it's due, so what the sound server still has queued would make the
        // sound late: ask for it that much earlier. The delay is per media, so set it again on every start
        // (off libVLC's thread: calling back into it from its own event can deadlock).
        player.Playing += (_, _) => Task.Run(() =>
        {
            try { player.SetAudioDelay(-LeadUs); } catch { /* player gone */ }
        });
    }

    /// <summary>How much earlier libVLC hands the sound over: the server's queue plus a block or so.</summary>
    private const long LeadUs = 100_000;

    private sealed class Sink
    {
        private readonly object _gate = new();
        private IntPtr _stream;
        private uint _rate;
        private uint _channels;
        private const int QueuedMs = 60;

        public readonly MediaPlayer.LibVLCAudioSetupCb SetupCb;
        public readonly MediaPlayer.LibVLCAudioCleanupCb CleanupCb;
        public readonly MediaPlayer.LibVLCAudioPlayCb PlayCb;
        public readonly MediaPlayer.LibVLCAudioFlushCb FlushCb;

        public Sink()
        {
            SetupCb = Setup;
            CleanupCb = Cleanup;
            PlayCb = Play;
            FlushCb = (_, _) => Flush();
        }

        private int Setup(ref IntPtr opaque, ref IntPtr format, ref uint rate, ref uint channels)
        {
            // Ask libVLC for 16-bit stereo (it converts and downmixes), at the file's own rate.
            // LibVLCSharp passes libVLC's char[4] format as "ref IntPtr": write exactly those 4 bytes, no more.
            ref var chars = ref System.Runtime.CompilerServices.Unsafe.As<IntPtr, byte>(ref format);
            var s16 = "S16N"u8;
            for (var i = 0; i < 4; i++) System.Runtime.CompilerServices.Unsafe.Add(ref chars, i) = s16[i];
            channels = Math.Clamp(channels, 1, 2);
            if (rate is < 8000 or > 192000) rate = 48000;
            lock (_gate)
            {
                Close();
                var spec = new SampleSpec { Format = SampleS16Le, Rate = rate, Channels = (byte)channels };
                var bytesPerSecond = rate * channels * 2;
                // About 60 ms queued at the sound server: short enough to stay in sync with the picture.
                var attr = new BufferAttr
                {
                    MaxLength = uint.MaxValue,
                    TLength = (uint)(bytesPerSecond * QueuedMs / 1000),
                    PreBuf = uint.MaxValue,
                    MinReq = uint.MaxValue,
                    FragSize = uint.MaxValue,
                };
                try
                {
                    _stream = pa_simple_new(null, "Savefile", PlaybackDirection, null, "Video", ref spec, IntPtr.Zero, ref attr, out var error);
                    if (_stream == IntPtr.Zero)
                    {
                        if (Interlocked.Exchange(ref _failedLogged, 1) == 0)
                            Log.Warn($"Sound: couldn't open a PulseAudio/PipeWire stream (error {error}); this video plays without sound");
                        return -1; // libVLC then plays without sound instead of failing
                    }
                }
                catch (Exception ex)
                {
                    if (Interlocked.Exchange(ref _failedLogged, 1) == 0) Log.Warn($"Sound: libpulse-simple failed: {ex.Message}");
                    return -1;
                }
                _rate = rate;
                _channels = channels;
            }
            return 0;
        }

        private void Play(IntPtr data, IntPtr samples, uint count, long pts)
        {
            IntPtr s;
            lock (_gate) s = _stream;
            if (s == IntPtr.Zero || count == 0) return;
            // libVLC hands sound over ahead of time (its file caching), stamped with when it should be heard.
            // Hold it back until it's due, minus what's already queued at the server, so it lines up with the picture.
            var early = (pts - (VlcBootstrap.LibVLC?.Clock ?? pts)) / 1000 - QueuedMs;
            if (early > 2) Thread.Sleep((int)Math.Min(early, 1000));
            // Blocks while the server's buffer is full: that paces libVLC's sound at real time.
            pa_simple_write(s, samples, (UIntPtr)(count * _channels * 2), out _);
        }

        private void Flush()
        {
            lock (_gate)
                if (_stream != IntPtr.Zero) pa_simple_flush(_stream, out _);
        }

        private void Cleanup(IntPtr opaque)
        {
            lock (_gate) Close();
        }

        private void Close()
        {
            if (_stream == IntPtr.Zero) return;
            pa_simple_free(_stream);
            _stream = IntPtr.Zero;
        }
    }
}
