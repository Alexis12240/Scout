"""Scout local embeddings worker. JSON-lines stdin/stdout; no network service."""
import json
import math
import os
from pathlib import Path
import sys
import time

LOCK = json.loads(Path(__file__).with_name("model-lock.json").read_text(encoding="utf-8"))
PROFILE = f"{LOCK['model']}@{LOCK['revision']}|text-f32|{LOCK['dimension']}|3000-350|v1"
_model = None
_device = None
_device_note = ""
_cuda_batch_limit = 4
_tuning = "Sin calibración"
_calibrated = False


def calibrate_maximum(model, texts):
    """Compare the same eight documents; retain the fastest successful result."""
    global _cuda_batch_limit, _calibrated, _tuning
    if (_calibrated or _device != "cuda" or len(texts) != 8
            or os.environ.get("SCOUT_PERFORMANCE") != "maximum"):
        return None
    import torch
    print(json.dumps({"event":"Calibrando Máximo rendimiento · comparando lotes 1, 2, 4 y 8"}), flush=True)
    # Warm up without attributing model/kernel initialization to a candidate.
    encode_batch(model, texts[:1])
    samples = []
    for requested in (1, 2, 4, 8):
        _cuda_batch_limit = requested
        torch.cuda.synchronize()
        start = time.perf_counter()
        vectors, actual = encode_batch(model, texts)
        torch.cuda.synchronize()
        elapsed = time.perf_counter() - start
        samples.append((elapsed, actual, vectors))
        # A failed allocation already found a safer bound. Do not retry larger.
        if actual < requested:
            break
    best = min(samples, key=lambda sample: sample[0])
    _cuda_batch_limit = best[1]
    _calibrated = True
    timings = "; ".join(f"lote {size}: {8/elapsed:.2f} fragmentos/s" for elapsed, size, _ in samples)
    _tuning = f"Calibración de sesión: {timings}. Elegido: {best[1]}; muestra de ocho textos, no garantía para otros documentos."
    print(json.dumps({"event":_tuning}), flush=True)
    return best[2], best[1]

def encode_batch(model, texts):
    """Keep FP32/profile unchanged; shrink only on allocation pressure."""
    global _cuda_batch_limit
    import torch
    size = min(_cuda_batch_limit if _device == "cuda" else 4, len(texts))
    while True:
        try:
            with torch.inference_mode():
                vectors = model.encode(texts, prompt="", normalize_embeddings=True,
                    batch_size=size, truncate_dim=LOCK["dimension"],
                    convert_to_numpy=True, show_progress_bar=False).tolist()
            return vectors, size
        except RuntimeError as exc:
            oom = "out of memory" in str(exc).lower() or "cuda oom" in str(exc).lower()
            if _device != "cuda" or not oom or size <= 1:
                raise
            size = max(1, size // 2)
            _cuda_batch_limit = size
            torch.cuda.empty_cache()
            print(json.dumps({"event":f"Ajustando lote CUDA a {size} por memoria disponible"}), flush=True)

def select_device(torch):
    global _device, _device_note
    if _device is not None:
        return _device
    requested = os.environ.get("SCOUT_DEVICE", "auto").lower()
    if requested not in ("auto", "cpu", "cuda"):
        raise ValueError("Dispositivo desconocido")
    # Avoid even probing CUDA when CPU is explicit or Auto is on battery. A
    # power-policy transition restarts this worker between completed requests.
    saving = requested == "auto" and os.environ.get("SCOUT_ON_BATTERY", "0") == "1"
    available = False if requested == "cpu" or saving else torch.cuda.is_available()
    if requested == "cuda" and not available:
        raise RuntimeError("CUDA no disponible. Prepara GPU NVIDIA en el instalador y verifica el controlador, o selecciona Auto/CPU.")
    _device = "cuda" if available and requested != "cpu" else "cpu"
    _device_note = "CUDA NVIDIA FP32" if _device == "cuda" else "CPU (Auto en batería)" if saving else "CPU (seleccionada o sin CUDA compatible instalada)"
    return _device

def info():
    import torch
    device = select_device(torch)
    return {"model": LOCK["model"], "revision": LOCK["revision"], "dimension": LOCK["dimension"], "profile": PROFILE, "loaded": _model is not None,
            "device": device, "gpu_name": torch.cuda.get_device_name(0) if device == "cuda" else None, "device_note": _device_note,
            "gpu_allocated_mb": torch.cuda.memory_allocated()/1048576 if device == "cuda" else 0,
            "gpu_reserved_mb": torch.cuda.memory_reserved()/1048576 if device == "cuda" else 0,
            "gpu_peak_mb": torch.cuda.max_memory_reserved()/1048576 if device == "cuda" else 0,
            "tuning": _tuning}

def load_model():
    global _model, _device, _device_note
    if _model is None:
        print(json.dumps({"event":"Preparando dependencias del modelo"}), flush=True)
        import torch
        from sentence_transformers import SentenceTransformer
        torch.set_num_threads(max(1,min(int(os.environ.get("SCOUT_THREADS", "2")), os.cpu_count() or 1)))
        device = select_device(torch)
        if device == "cuda":
            torch.backends.cuda.matmul.allow_tf32 = False
            torch.cuda.set_per_process_memory_fraction(0.8)
        print(f"Scout: cargando EmbeddingGemma 2 para texto ({device}/float32).", file=sys.stderr, flush=True)
        print(json.dumps({"event":"Descargando / verificando caché y cargando EmbeddingGemma 2"}), flush=True)
        def create(device_name):
            return SentenceTransformer(
                LOCK["model"], revision=LOCK["revision"], device=device_name,
                config_kwargs={"vision_config": None, "audio_config": None},
                model_kwargs={"torch_dtype": torch.float32}, trust_remote_code=False)
        try:
            _model = create(device)
        except RuntimeError as exc:
            if device != "cuda" or os.environ.get("SCOUT_DEVICE", "auto").lower() != "auto":
                raise
            import gc
            gc.collect()
            torch.cuda.empty_cache()
            _device = "cpu"
            _device_note = "CPU: GPU no pudo cargar el modelo: " + str(exc)[:160]
            print(json.dumps({"event":"GPU sin memoria/soporte; cargando el mismo modelo en CPU"}), flush=True)
            _model = create("cpu")
        print(json.dumps({"event":"Modelo cargado; procesando texto localmente"}), flush=True)
        config = _model[0].auto_model.config
        if getattr(config, "model_type", "") != "embedding_gemma2":
            _model = None
            raise RuntimeError("El modelo cargado no es EmbeddingGemma 2. No se usa otro modelo como sustituto.")
    return _model

def dispatch(request):
    global _device, _device_note
    op = request.get("op")
    if op == "info":
        return info()
    if op != "embed":
        raise ValueError("Operación desconocida")
    texts = request.get("texts")
    if not isinstance(texts, list) or not 1 <= len(texts) <= 8 or not all(isinstance(t, str) and len(t) <= 16000 for t in texts):
        raise ValueError("Se requieren de uno a ocho textos de hasta 16000 caracteres")
    kind = request.get("kind", "document")
    if kind == "query":
        texts = ["task: search result | query: " + text for text in texts]
    elif kind == "code_query":
        texts = ["task: code retrieval | query: " + text for text in texts]
    elif kind != "document":
        raise ValueError("Tipo de embedding desconocido")
    start = time.perf_counter()
    model = load_model()
    load_ms = (time.perf_counter() - start) * 1000
    start = time.perf_counter()
    tuning_performed = False
    try:
        calibrated = calibrate_maximum(model, texts) if kind == "document" else None
        tuning_performed = calibrated is not None
        vectors, batch_size = calibrated if calibrated is not None else encode_batch(model, texts)
    except RuntimeError as exc:
        if _device != "cuda" or os.environ.get("SCOUT_DEVICE", "auto").lower() != "auto":
            raise
        # Keep the same FP32 model/profile; never silently switch embedding models.
        print(json.dumps({"event":"GPU no pudo codificar; reintentando este lote en CPU"}), flush=True)
        model.to("cpu")
        _device = "cpu"
        _device_note = "CPU: fallback después de error CUDA: " + str(exc)[:160]
        import torch
        torch.cuda.empty_cache()
        vectors, batch_size = encode_batch(model, texts)
    if any(len(v) != LOCK["dimension"] or not all(math.isfinite(x) for x in v) for v in vectors):
        raise ValueError("El modelo produjo vectores inválidos")
    return {**info(), "vectors": vectors, "load_ms": load_ms,
            "encode_ms": (time.perf_counter() - start) * 1000, "batch_size": batch_size,
            "tuning_performed": tuning_performed}

def watch_owner():
    """Exit only this worker if the explicitly identified Scout owner disappears."""
    owner = int(os.environ.get("SCOUT_OWNER_PID", "0"))
    if owner <= 0:
        return
    import threading
    def monitor():
        if os.name == "nt":
            import ctypes
            kernel = ctypes.WinDLL("kernel32", use_last_error=True)
            kernel.OpenProcess.restype = ctypes.c_void_p
            kernel.WaitForSingleObject.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
            kernel.CloseHandle.argtypes = [ctypes.c_void_p]
            handle = kernel.OpenProcess(0x00100000, False, owner)
            if handle:
                kernel.WaitForSingleObject(handle, 0xFFFFFFFF)
                kernel.CloseHandle(handle)
                os._exit(0)
    threading.Thread(target=monitor, daemon=True).start()

def main():
    watch_owner()
    for line in sys.stdin:
        request = {}
        try:
            request = json.loads(line)
            result = dispatch(request)
            response = {"id": request.get("id"), "ok": True, **result}
        except Exception as exc:
            response = {"id": request.get("id"), "ok": False, "error": f"{type(exc).__name__}: {exc}"}
        print(json.dumps(response, ensure_ascii=False, allow_nan=False), flush=True)

if __name__ == "__main__":
    main()
