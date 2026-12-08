#!/usr/bin/env python3
"""Makes the two small sounds that aren't save jingles: sounds/shot.wav (a screenshot was taken)
and sounds/fail.wav (a clip or screenshot could not be saved). Chiptune, like the jingles
(those come from Savefile's scripts/make-save-sound.py). Only the standard library.

    python3 tools/art/make-sounds.py
"""
import math
import os
import struct
import wave

RATE = 44100
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))


def hz(midi):
    return 440.0 * 2 ** ((midi - 69) / 12)


def pulse(notes, length):
    """notes: (start s, length s, midi, volume, duty). Volume steps down 60 times a second, like a sound chip."""
    out = [0.0] * int(length * RATE)
    for start, dur, midi, vol, duty in notes:
        phase = 0.0
        f = hz(midi)
        for i in range(int(dur * RATE)):
            t = i / RATE
            step = int(t * 60)
            env = max(0.0, 1.0 - step / (dur * 60)) ** 1.5
            phase = (phase + f / RATE) % 1.0
            # a slightly softened square edge so it doesn't fizz
            s = 1.0 if phase < duty else -1.0
            edge = min(phase, abs(phase - duty), 1 - phase) * RATE / f / 2
            s *= min(1.0, edge + 0.35)
            k = int(start * RATE) + i
            if k < len(out):
                out[k] += s * vol * env
    return out


def save(name, samples):
    path = os.path.join(ROOT, "sounds", name)
    peak = max(1e-9, max(abs(s) for s in samples))
    gain = min(1.0, 0.5 / peak)
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        fade = int(0.01 * RATE)
        n = len(samples)
        frames = bytearray()
        for i, s in enumerate(samples):
            a = min(1.0, i / fade, (n - i) / fade)
            frames += struct.pack("<h", int(max(-1, min(1, s * gain * a)) * 32767))
        w.writeframes(bytes(frames))
    print(path)


# A camera's two quick clicks, as high blips.
save("shot.wav", pulse([(0.0, 0.05, 96, 0.5, 0.125), (0.07, 0.11, 103, 0.5, 0.25)], 0.24))
# "Nope": two low notes, the second lower.
save("fail.wav", pulse([(0.0, 0.14, 55, 0.5, 0.5), (0.17, 0.26, 50, 0.5, 0.5)], 0.5))
