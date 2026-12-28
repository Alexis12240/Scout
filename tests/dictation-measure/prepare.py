"""Recordings to compare dictation engines: orders read by synthetic voices and sentences read by people (FLEURS es_419, CC BY 4.0)."""
import csv, pathlib, re, sys, tarfile, wave
import numpy as np, sherpa_onnx, soundfile

out, voices, fleurs = map(pathlib.Path, sys.argv[1:4])
ORDERS = """Abre Spotify
Abre el bloc de notas
Cierra el navegador
Sube el volumen
Baja el volumen a la mitad
Pon música de Natalia Lafourcade
Reproduce Hasta la raíz en Spotify
Busca el contrato de la renta
Busca las fotos de la playa
Abre la carpeta de descargas
Muéstrame los documentos de ayer
Pon un temporizador de cinco minutos
Activa el modo oscuro
Limpia el portapapeles
Abre WhatsApp
Abre la configuración de Windows
Busca la presentación de química
Apaga la computadora
Pausa la canción
Siguiente canción
Encuentra el recibo de la luz
Abre Visual Studio Code
Busca en internet el clima de Cancún
Quita el sonido""".splitlines()

def save(path, samples, rate):
    path.parent.mkdir(parents=True, exist_ok=True)
    if rate != 16000:
        import soxr
        samples = soxr.resample(samples, rate, 16000)
    with wave.open(str(path), "wb") as f:
        f.setnchannels(1); f.setsampwidth(2); f.setframerate(16000)
        f.writeframes((np.clip(samples, -1, 1) * 32767).astype("<i2").tobytes())

rows, random = [], np.random.default_rng(1)
models = [p for p in sorted(voices.iterdir()) if p.is_dir()]
for i, text in enumerate(ORDERS):
    folder = models[i % len(models)]
    tts = sherpa_onnx.OfflineTts(sherpa_onnx.OfflineTtsConfig(model=sherpa_onnx.OfflineTtsModelConfig(vits=sherpa_onnx.OfflineTtsVitsModelConfig(
        model=str(next(folder.glob("*.onnx"))), tokens=str(folder / "tokens.txt"), data_dir=str(folder / "espeak-ng-data")), num_threads=4)))
    audio = tts.generate(text + ".", sid=0, speed=1.0)
    x = np.array(audio.samples, dtype=np.float32); x *= .3 / max(abs(x).max(), 1e-6)
    x = np.concatenate([np.zeros(audio.sample_rate * 3 // 10), x, np.zeros(audio.sample_rate * 6 // 10)]).astype(np.float32)
    save(out / "ordenes" / f"{i:02}.wav", x, audio.sample_rate); rows.append((f"ordenes/{i:02}.wav", text))
    # The same, quiet and with a fan-like noise, as with a laptop microphone on a desk.
    noise = np.cumsum(random.standard_normal(len(x))); noise -= np.convolve(noise, np.ones(400) / 400, "same"); noise /= noise.std()
    speech = np.sqrt((x[abs(x) > .01] ** 2).mean())
    save(out / "ruido" / f"{i:02}.wav", (.15 * (x + noise.astype(np.float32) * speech / 10 ** (12 / 20))).astype(np.float32), audio.sample_rate)
    rows.append((f"ruido/{i:02}.wav", text))
orders = list(rows)
texts = {r[1]: r[2] for r in csv.reader(open(fleurs / "dev.tsv", encoding="utf-8"), delimiter="\t", quoting=csv.QUOTE_NONE)}
count = 0
with tarfile.open(fleurs / "dev.tar.gz") as tar:
    for member in tar:
        text = texts.get(pathlib.PurePosixPath(member.name).name)
        if not member.isfile() or not text or re.search(r"\d", text): continue
        x, rate = soundfile.read(tar.extractfile(member), dtype="float32")
        if len(x) / rate > 12: continue
        save(out / "personas" / f"{count:02}.wav", x, rate); rows.append((f"personas/{count:02}.wav", text)); count += 1
        if count == 24: break
# The same orders with someone else talking behind, as with a film on.
def read(name):
    with wave.open(str(out / name)) as f: return np.frombuffer(f.readframes(f.getnframes()), "<i2").astype(np.float32) / 32768
for i, (name, text) in enumerate(orders[::2]):
    x, film = read(name), np.resize(read(f"personas/{i:02}.wav")[8000:], len(read(name)))
    save(out / "pelicula" / f"{i:02}.wav", x + film * np.sqrt((x[abs(x) > .01] ** 2).mean() / (film[abs(film) > .01] ** 2).mean()) * 10 ** (-10 / 20), 16000)
    rows.append((f"pelicula/{i:02}.wav", text))
(out / "list.tsv").write_text("".join(f"{a}\t{b}\n" for a, b in rows), encoding="utf-8")
print(len(rows), "recordings;", [p.name for p in models])
