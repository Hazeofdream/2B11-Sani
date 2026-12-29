"""Makes the mortar's close-up sounds: python tools/make_sounds.py assets/sounds (needs numpy)."""
import sys
import wave
from pathlib import Path

import numpy as np

RATE = 48000
random = np.random.default_rng(120)


def seconds(length):
    return np.arange(int(length * RATE)) / RATE


def noise(length, low, high):
    """White noise between two frequencies."""
    spectrum = np.fft.rfft(random.standard_normal(int(length * RATE)))
    frequency = np.fft.rfftfreq(int(length * RATE), 1 / RATE)
    spectrum *= 1 / (1 + (low / np.maximum(frequency, 1)) ** 4) / (1 + (frequency / high) ** 4)
    result = np.fft.irfft(spectrum, int(length * RATE))
    return result / np.abs(result).max()


def ring(t, frequencies, decay):
    """The barrel, struck."""
    return sum(np.sin(2 * np.pi * f * t + i) * np.exp(-t * decay * (1 + i * 0.4)) / (i + 1)
               for i, f in enumerate(frequencies))


def fire():
    t = seconds(1.8)
    pitch = 38 + 75 * np.exp(-t * 16)
    thump = np.sin(2 * np.pi * np.cumsum(pitch) / RATE) * np.exp(-t * 5.5)
    crack = noise(1.8, 300, 6000) * np.exp(-t * 45)
    blast = noise(1.8, 40, 900) * np.exp(-t * 9)
    tail = noise(1.8, 60, 380) * np.exp(-t * 2.8) * np.minimum(t * 12, 1)
    return np.tanh(2.2 * (thump + 0.75 * crack + 0.8 * blast + 0.3 * tail + 0.13 * ring(t, (412, 655, 1043), 7)))


def load():
    t = seconds(0.62)
    slide = noise(0.62, 700, 4200) * np.interp(t, (0, 0.04, 0.5, 0.56, 0.62), (0, 0.16, 0.42, 0, 0))
    slide *= 1 + 0.35 * np.sin(2 * np.pi * (24 * t + 26 * t ** 2))
    clank = np.zeros_like(t)
    for start, strength in ((0.01, 0.3), (0.55, 1)):
        i = int(start * RATE)
        rest = t[:len(t) - i]
        clank[i:] += strength * (ring(rest, (523, 811, 1390, 2210), 28) + 0.5 * noise(0.62, 500, 5000)[:len(rest)] * np.exp(-rest * 120))
    return np.tanh(slide + 0.6 * clank)


def strikes(length, hits, frequencies, decay, click):
    """Metal parts that hit each other: (time, strength) of each hit."""
    t = seconds(length)
    result = np.zeros_like(t)
    for start, strength in hits:
        i = int(start * RATE)
        rest = t[:len(t) - i]
        hit = ring(rest, frequencies, decay) + click * noise(length, 600, 7000)[:len(rest)] * np.exp(-rest * 160)
        result[i:] += strength * hit
    return result


def thud(length, pitch, decay):
    """Something heavy that lands on soil."""
    t = seconds(length)
    low = np.sin(2 * np.pi * np.cumsum(pitch * (1 + 0.9 * np.exp(-t * 30))) / RATE) * np.exp(-t * decay)
    return low + 0.45 * noise(length, 90, 1100) * np.exp(-t * decay * 1.6)


def plate():
    return np.tanh(1.6 * thud(0.8, 58, 11) + 0.45 * strikes(0.8, ((0.0, 1), (0.07, 0.4)), (287, 498, 871, 1420), 17, 0.6))


def legs():
    t = seconds(0.75)
    slide = noise(0.75, 1200, 6500) * np.interp(t, (0, 0.05, 0.4, 0.5, 0.75), (0, 0.12, 0.22, 0, 0))
    slide *= 1 + 0.5 * np.sign(np.sin(2 * np.pi * 21 * t))
    return np.tanh(slide + 0.7 * strikes(0.75, ((0.02, 0.45), (0.48, 1), (0.53, 0.35)), (934, 1571, 2640, 4120), 34, 0.8))


def feet():
    first, second = thud(0.7, 74, 17), np.roll(thud(0.7, 81, 17), int(0.055 * RATE))
    second[:int(0.055 * RATE)] = 0
    rattle = strikes(0.7, ((0.0, 0.7), (0.055, 1), (0.13, 0.4), (0.19, 0.2)), (1130, 1822, 2977), 30, 0.7)
    return np.tanh(1.3 * (first + 0.8 * second) + 0.3 * rattle)


def wood(length, pitch, decay):
    """A hollow box, struck."""
    t = seconds(length)
    tone = sum(np.sin(2 * np.pi * pitch * f * t + i) * np.exp(-t * decay * (1 + i * 0.6)) / (1 + i)
               for i, f in enumerate((1, 1.62, 2.41, 3.77)))
    return tone + 0.8 * noise(length, 150, 2600) * np.exp(-t * decay * 2.2)


def crate():
    """Both ends hit the ground, one just after the other, and the rounds settle."""
    result = thud(0.6, 66, 15) + 0.8 * wood(0.6, 135, 24)
    for start, strength in ((0.045, 0.7), (0.12, 0.25)):
        i = int(start * RATE)
        result[i:] += strength * wood(0.6, 158, 28)[:-i]
    return np.tanh(1.4 * result + 0.12 * strikes(0.6, ((0.05, 1), (0.1, 0.5)), (720, 1190, 1930), 26, 0.3))


def lid():
    """The latches, the hinges, and the lid as it falls against the ground."""
    t = seconds(0.95)
    creak = noise(0.95, 500, 2400) * np.interp(t, (0, 0.08, 0.3, 0.5, 0.56, 0.95), (0, 0.1, 0.16, 0.08, 0, 0))
    creak *= 0.5 + 0.5 * np.sign(np.sin(2 * np.pi * (46 * t + 30 * t ** 2)))
    result = creak + 0.3 * strikes(0.95, ((0.0, 1), (0.05, 0.8)), (1480, 2310, 3650), 48, 0.7)
    for start, strength in ((0.58, 0.8), (0.66, 0.25)):
        i = int(start * RATE)
        result[i:] += strength * wood(0.95, 210, 30)[:-i]
    return np.tanh(result)


def save(path, samples):
    samples = samples / np.abs(samples).max() * 0.92
    fade = int(0.01 * RATE)
    samples[-fade:] *= np.linspace(1, 0, fade)
    with wave.open(str(path), "wb") as file:
        file.setnchannels(1)
        file.setsampwidth(2)
        file.setframerate(RATE)
        file.writeframes((samples * 32767).astype("<i2").tobytes())


if __name__ == "__main__":
    folder = Path(sys.argv[1])
    folder.mkdir(parents=True, exist_ok=True)
    save(folder / "fire.wav", fire())
    save(folder / "load.wav", load())
    save(folder / "plate.wav", plate())
    save(folder / "legs.wav", legs())
    save(folder / "feet.wav", feet())
    save(folder / "crate.wav", crate())
    save(folder / "lid.wav", lid())
