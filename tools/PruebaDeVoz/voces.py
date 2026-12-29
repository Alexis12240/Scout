"""Voces artificiales para comprobar la prueba en la nube: voces.py <frases.tsv> <carpeta> <voz.onnx>.
En los tres puntos calla dos segundos, las órdenes de siempre empiezan con un golpe de tecla, y a la parte de la música le suma un acorde."""
import sys, os, re, wave
import numpy as np, soxr
from piper import PiperVoice

phrases, folder, model = sys.argv[1:4]
os.makedirs(folder, exist_ok=True)
voice = PiperVoice.load(model)
random = np.random.default_rng(1)

def speak(text):
    return np.concatenate([np.frombuffer(c.audio_int16_bytes, "<i2").astype("float32") / 32768 for c in voice.synthesize(text)])

for line in open(phrases, encoding="utf-8"):
    name, group, say = line.rstrip("\n").split("\t")
    rate = voice.config.sample_rate
    parts = []
    for i, part in enumerate(p.strip() for p in say.split("…")):
        if i: parts.append(np.zeros(rate * 2, "float32"))
        parts.append(speak(part))
    x = soxr.resample(np.concatenate([np.zeros(rate // 2, "float32"), *parts, np.zeros(rate // 2, "float32")]), rate, 16000)
    x = x * .3 / max(1e-3, abs(x).max()) + random.normal(0, 3e-4, len(x))
    if group.startswith("Órdenes"):  # The key that starts the recording, three times louder than the voice.
        n = 320
        blow = random.normal(0, 1, n) * np.exp(-np.arange(n) / 64)
        x[800:800 + n] += .9 * blow / abs(blow).max()
    if group.startswith("Con música"):
        t = np.arange(len(x)) / 16000
        x = x + sum(.02 * np.sin(2 * np.pi * f * t) * (.6 + .4 * np.sin(2 * np.pi * 2 * t)) for f in (220, 277, 330, 440))
    with wave.open(os.path.join(folder, name + ".wav"), "wb") as out:
        out.setnchannels(1); out.setsampwidth(2); out.setframerate(16000)
        out.writeframes((np.clip(x, -1, 1) * 32767).astype("<i2").tobytes())
