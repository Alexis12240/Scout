"""Frases con pausas a la mitad, con una voz artificial: voces.py <carpeta> <voz.onnx>. «[1.5]» son segundos callados."""
import sys, os, re, wave
import numpy as np, soxr
from piper import PiperVoice

folder, model = sys.argv[1:3]
os.makedirs(folder, exist_ok=True)
voice = PiperVoice.load(model)
random = np.random.default_rng(1)
halves = [("abre", "Abre", "la carpeta de descargas"), ("musica", "Pon música de Caifanes", "en Spotify"),
          ("volumen", "Baja el volumen", "al veinte"), ("anota", "Anota que", "mañana hay junta"),
          ("busca", "Busca", "el contrato de la casa"), ("recuerda", "Recuérdame a las ocho", "llamar al doctor")]
lines = [(f"{name}-{pause}", f"{a} [{pause}] {b}") for name, a, b in halves for pause in ("0.5", "1.0", "1.5", "2.0", "3.0")]
lines += [("corrige-1", "Pon a Molotov, no, mejor a Caifanes en Spotify"), ("corrige-2", "Sube el volumen al ochenta, no, al treinta"),
          ("corrige-3", "Abre Word, digo, Excel"), ("corrige-4", "Recuérdame a las cinco, perdón, a las seis llamar a Ana"),
          ("titubea-1", "Eh, este, abre el, abre el Excel"), ("titubea-2", "Sube, sube el volumen al cincuenta"),
          ("sola-1", "Baja el volumen"), ("sola-2", "Pon música de Caifanes")]

def speak(text):
    x = np.concatenate([np.frombuffer(c.audio_int16_bytes, "<i2").astype("float32") / 32768 for c in voice.synthesize(text)])
    loud = np.flatnonzero(abs(x) > .01)  # The pause is the one that is asked for, without the silence of the voice.
    return x[loud[0]:loud[-1] + 1]

rate = voice.config.sample_rate
with open(os.path.join(folder, "frases.tsv"), "w", encoding="utf-8") as index:
    for name, say in lines:
        parts = re.split(r"\s*\[([\d.]+)\]\s*", say)
        sound = [np.zeros(int(rate * float(p)), "float32") if i % 2 else speak(p) for i, p in enumerate(parts)]
        first = .3 + len(sound[0]) / rate
        x = np.concatenate([np.zeros(int(rate * .3), "float32"), *sound])
        total = len(x) / rate
        x = soxr.resample(x, rate, 16000)
        x = x * .3 / abs(x).max() + random.normal(0, 3e-4, len(x))
        with wave.open(os.path.join(folder, name + ".wav"), "wb") as out:
            out.setnchannels(1); out.setsampwidth(2); out.setframerate(16000)
            out.writeframes((np.clip(x, -1, 1) * 32767).astype("<i2").tobytes())
        index.write(f"{name}\t{say}\t{first:.2f}\t{total:.2f}\n")
