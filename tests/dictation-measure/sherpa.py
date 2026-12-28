"""Accuracy, time to the first words and memory of one sherpa-onnx engine: sherpa.py folder models engine results.tsv"""
import pathlib, sys, time, wave
import numpy as np, psutil, sherpa_onnx

folder, models, engine, results = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2]), sys.argv[3], sys.argv[4]
m = models / engine
def one(pattern): return str(sorted(m.glob(pattern), key=lambda p: ("int8" not in p.name, p.name))[0])
start = time.perf_counter(); live = False
if "nemotron" in engine or "zipformer" in engine:
    live = True
    asr = sherpa_onnx.OnlineRecognizer.from_transducer(tokens=one("tokens.txt"), encoder=one("encoder*.onnx"), decoder=one("decoder*.onnx"), joiner=one("joiner*.onnx"), num_threads=4, decoding_method="greedy_search")
elif "canary" in engine:
    asr = sherpa_onnx.OfflineRecognizer.from_nemo_canary(encoder=one("encoder*.onnx"), decoder=one("decoder*.onnx"), tokens=one("tokens.txt"), src_lang="es", tgt_lang="es", num_threads=4)
elif "cohere" in engine:
    asr = sherpa_onnx.OfflineRecognizer.from_cohere_transcribe(encoder=one("encoder*.onnx"), decoder=one("decoder*.onnx"), tokens=one("tokens.txt"), language="es", num_threads=4)
elif "moonshine" in engine:
    asr = sherpa_onnx.OfflineRecognizer.from_moonshine_v2(encoder=one("encoder*"), decoder=one("decoder*"), tokens=one("tokens.txt"), num_threads=4)
else:
    asr = sherpa_onnx.OfflineRecognizer.from_transducer(tokens=one("tokens.txt"), encoder=one("encoder*.onnx"), decoder=one("decoder*.onnx"), joiner=one("joiner*.onnx"), num_threads=4, model_type="nemo_transducer")
out = open(results, "a", encoding="utf-8")
def line(group, variant, name, seconds, ms, text): out.write("\t".join([engine, group, variant, name, f"{seconds:.2f}", f"{ms:.0f}", " ".join(text.split())]) + "\n"); out.flush()
line("load", "load", "-", 0, (time.perf_counter() - start) * 1000, "")
def read(path):
    with wave.open(str(path)) as f: return np.frombuffer(f.readframes(f.getnframes()), "<i2").astype(np.float32) / 32768
def offline(x):
    begin = time.perf_counter(); s = asr.create_stream(); s.accept_waveform(16000, x); asr.decode_stream(s)
    return s.result.text, (time.perf_counter() - begin) * 1000
def online(x):
    """Fed every 100 ms, as the microphone does. First words: audio heard by then plus what was spent computing it."""
    s = asr.create_stream()
    if "nemotron" in engine: s.set_option("language", "es-US")
    spent = 0; first = None; x = np.concatenate([x, np.zeros(16000, np.float32)])
    for at in range(0, len(x), 1600):
        begin = time.perf_counter(); s.accept_waveform(16000, x[at:at + 1600])
        while asr.is_ready(s): asr.decode_stream(s)
        text = asr.get_result(s); took = time.perf_counter() - begin; spent += took
        if first is None and text.strip(): first = (at + 1600) / 16 + took * 1000
    s.input_finished()
    while asr.is_ready(s): asr.decode_stream(s)
    return asr.get_result(s), spent * 1000, first or -1
offline(read(folder / "ordenes/00.wav")) if not live else online(read(folder / "ordenes/00.wav"))
for row in (folder / "list.tsv").read_text(encoding="utf-8").splitlines():
    name, _ = row.split("\t"); x = read(folder / name); group = name.split("/")[0]
    if live:
        text, ms, first = online(x); line(group, "es", name, len(x) / 16000, ms, text); line(group, "primera palabra", name, len(x) / 16000, first, "")
    else:
        text, ms = offline(x); line(group, "es", name, len(x) / 16000, ms, text)
        for seconds in (1, 2):
            if len(x) > seconds * 16000: text, ms = offline(x[:seconds * 16000]); line(group, f"parcial {seconds} s es", name, seconds, ms, text)
info = psutil.Process().memory_info()
line("memory", "memory", "-", 0, getattr(info, "peak_wset", info.rss) / 1048576, "")
