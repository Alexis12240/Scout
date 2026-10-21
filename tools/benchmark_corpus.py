"""Isolated document-embedding throughput runs. No Scout indexes are opened.

Run one backend per invocation, then alternate invocation order for comparisons.
The corpus has no human qrels: this tool makes no retrieval-quality claim.
"""
import argparse
import ctypes
from datetime import datetime, timezone
import hashlib
import json
import math
import os
from pathlib import Path
import platform
import queue
import signal
import socket
import struct
import subprocess
import sys
import threading
import time
import urllib.request
import zipfile

from sample_semantic_corpus import digest

ROOT = Path(__file__).resolve().parents[1]
MODEL_SHA256 = "2188ac1deca4b77dffefd603c2776a9d76d9d74ec01841392982ebb840b09135"
BUNDLE_SHA256 = "53758a131e48b51b284a41cec997a89446286b90340dd30f33f7e2532d1b7195"


class _SystemPowerStatus(ctypes.Structure):
    _fields_ = [("ACLineStatus", ctypes.c_ubyte), ("BatteryFlag", ctypes.c_ubyte),
                ("BatteryLifePercent", ctypes.c_ubyte), ("SystemStatusFlag", ctypes.c_ubyte),
                ("BatteryLifeTime", ctypes.c_uint32), ("BatteryFullLifeTime", ctypes.c_uint32)]


def _decode_power_status(status):
    return {"available": True, "method": "Windows GetSystemPowerStatus", "ac_line_status_raw": status.ACLineStatus,
            "on_ac": {0: False, 1: True}.get(status.ACLineStatus), "battery_flag_raw": status.BatteryFlag,
            "battery_present": None if status.BatteryFlag == 255 else not bool(status.BatteryFlag & 128),
            "battery_percent": status.BatteryLifePercent if status.BatteryLifePercent <= 100 else None,
            "battery_saver": bool(status.SystemStatusFlag), "system_status_flag_raw": status.SystemStatusFlag,
            "battery_life_seconds": None if status.BatteryLifeTime == 0xFFFFFFFF else status.BatteryLifeTime,
            "battery_full_life_seconds": None if status.BatteryFullLifeTime == 0xFFFFFFFF else status.BatteryFullLifeTime}


def _power_snapshot():
    if os.name != "nt": return {"available": False, "method": "Windows GetSystemPowerStatus", "reason": "non-Windows host"}
    try:
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        getter = kernel.GetSystemPowerStatus
        getter.argtypes = [ctypes.POINTER(_SystemPowerStatus)]
        getter.restype = ctypes.c_int
        status = _SystemPowerStatus()
        if not getter(ctypes.byref(status)):
            return {"available": False, "method": "Windows GetSystemPowerStatus", "win_error": ctypes.get_last_error()}
        return _decode_power_status(status)
    except (AttributeError, OSError) as error:
        return {"available": False, "method": "Windows GetSystemPowerStatus", "reason": type(error).__name__}


def environment_snapshot():
    """Point observations for future runs only; never backfill earlier reports."""
    return {"captured_utc": datetime.now(timezone.utc).isoformat(timespec="milliseconds"),
            "monotonic_ns": time.monotonic_ns(),
            "platform": {"system": platform.system(), "release": platform.release(), "version": platform.version(), "machine": platform.machine()},
            "python": {"implementation": platform.python_implementation(), "version": platform.python_version(), "executable_name": Path(sys.executable).name},
            "power": _power_snapshot(),
            "scope": "point observation, not continuous monitoring; temperature and unrelated CPU/GPU load are not measured"}


def sha_file(path):
    value = hashlib.sha256()
    with Path(path).open("rb") as stream:
        for block in iter(lambda: stream.read(1024*1024), b""): value.update(block)
    return value.hexdigest()


def validate_corpus(corpus):
    body = {key: value for key, value in corpus.items() if key != "corpus_sha256"}
    if corpus.get("schema_version") != 1 or corpus.get("corpus_sha256") != digest(json.dumps(body, sort_keys=True, separators=(",", ":"), ensure_ascii=False, allow_nan=False)):
        raise ValueError("Corpus hash/schema mismatch")
    fragments = corpus.get("fragments")
    if not isinstance(fragments, list) or not fragments: raise ValueError("Empty corpus")
    identities = set()
    for row in fragments:
        if not isinstance(row.get("input"), str) or not row["input"] or len(row["input"]) > 16000 or digest(row["input"]) != row.get("input_sha256"):
            raise ValueError("Invalid or altered exact input")
        if row["input"] != "title: " + row["title"] + " | text: " + row["text"]:
            raise ValueError("Prepared input does not match title/text")
        key = (row["source_id"], row["ordinal"])
        if key in identities: raise ValueError("Duplicate input identity")
        identities.add(key)


class ProcessScope:
    """An owned process group/job; closing it also kills its descendants."""
    def __init__(self, command, log, env=None, pipe=False):
        self.process = None
        self.job = None
        self.completion_port = None
        self.job_assigned = False
        self.tree_stopped = False
        self.readers = []
        self.close_lock = threading.RLock()
        # Assign the job before the program can launch an interpreter/child that
        # inherits stderr. Otherwise a fast venv launcher can escape ownership.
        flags = getattr(subprocess, "CREATE_NO_WINDOW", 0) | (0x00000004 if os.name == "nt" else 0)
        self.process = subprocess.Popen(command, stdin=subprocess.PIPE if pipe else subprocess.DEVNULL, stdout=subprocess.PIPE if pipe else log, stderr=log, text=True, encoding="utf-8", env=env, creationflags=flags, start_new_session=os.name != "nt")
        if os.name == "nt":
            kernel = ctypes.WinDLL("kernel32", use_last_error=True)
            kernel.CreateJobObjectW.restype = ctypes.c_void_p
            kernel.CreateJobObjectW.argtypes = [ctypes.c_void_p, ctypes.c_wchar_p]
            kernel.SetInformationJobObject.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_void_p, ctypes.c_ulong]
            kernel.AssignProcessToJobObject.argtypes = [ctypes.c_void_p, ctypes.c_void_p]
            kernel.CloseHandle.argtypes = [ctypes.c_void_p]
            kernel.TerminateJobObject.argtypes = [ctypes.c_void_p, ctypes.c_uint]
            kernel.QueryInformationJobObject.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_void_p, ctypes.c_ulong, ctypes.c_void_p]
            kernel.CreateIoCompletionPort.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.c_ulong]
            kernel.CreateIoCompletionPort.restype = ctypes.c_void_p
            kernel.GetQueuedCompletionStatus.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_ulong), ctypes.POINTER(ctypes.c_size_t), ctypes.POINTER(ctypes.c_void_p), ctypes.c_ulong]
            self.kernel = kernel
            try:
                self.job = kernel.CreateJobObjectW(None, None)
                self.completion_port = kernel.CreateIoCompletionPort(ctypes.c_void_p(-1), None, 0, 1)
                data = ctypes.create_string_buffer(144 if ctypes.sizeof(ctypes.c_void_p) == 8 else 112)
                struct.pack_into("I", data, 16, 0x2000)  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                association = (ctypes.c_void_p * 2)(1, self.completion_port)
                if not self.job or not self.completion_port or not kernel.SetInformationJobObject(self.job, 9, data, len(data)) or not kernel.SetInformationJobObject(self.job, 7, association, ctypes.sizeof(association)) or not kernel.AssignProcessToJobObject(self.job, ctypes.c_void_p(self.process._handle)):
                    raise OSError(ctypes.get_last_error(), "Cannot create an owned process job; benchmark did not continue")
                self.job_assigned = True
                self._resume_primary_thread()
            except BaseException:
                self.close()
                raise

    def _resume_primary_thread(self):
        """Resume the suspended process using documented thread APIs only."""
        class ThreadEntry(ctypes.Structure):
            _fields_ = [("size", ctypes.c_ulong), ("usage", ctypes.c_ulong), ("thread_id", ctypes.c_ulong), ("owner_pid", ctypes.c_ulong), ("base_priority", ctypes.c_long), ("delta_priority", ctypes.c_long), ("flags", ctypes.c_ulong)]
        kernel = self.kernel
        kernel.CreateToolhelp32Snapshot.argtypes = [ctypes.c_ulong, ctypes.c_ulong]
        kernel.CreateToolhelp32Snapshot.restype = ctypes.c_void_p
        kernel.Thread32First.argtypes = [ctypes.c_void_p, ctypes.POINTER(ThreadEntry)]
        kernel.Thread32Next.argtypes = [ctypes.c_void_p, ctypes.POINTER(ThreadEntry)]
        kernel.OpenThread.argtypes = [ctypes.c_ulong, ctypes.c_int, ctypes.c_ulong]
        kernel.OpenThread.restype = ctypes.c_void_p
        kernel.ResumeThread.argtypes = [ctypes.c_void_p]
        kernel.ResumeThread.restype = ctypes.c_ulong
        snapshot = kernel.CreateToolhelp32Snapshot(0x00000004, 0)
        if snapshot == ctypes.c_void_p(-1).value: raise OSError(ctypes.get_last_error(), "Cannot inspect the owned suspended thread")
        try:
            entry = ThreadEntry();entry.size = ctypes.sizeof(entry)
            active = kernel.Thread32First(snapshot, ctypes.byref(entry))
            while active:
                if entry.owner_pid == self.process.pid:
                    thread = kernel.OpenThread(0x0002, False, entry.thread_id)
                    if not thread: raise OSError(ctypes.get_last_error(), "Cannot open the owned suspended thread")
                    try:
                        if kernel.ResumeThread(thread) == 0xFFFFFFFF: raise OSError(ctypes.get_last_error(), "Cannot resume the owned process")
                    finally: kernel.CloseHandle(thread)
                    return
                active = kernel.Thread32Next(snapshot, ctypes.byref(entry))
            raise RuntimeError("Owned suspended process has no primary thread")
        finally: kernel.CloseHandle(snapshot)

    def register_reader(self, reader):
        self.readers.append(reader)

    def _wait_job_empty(self, timeout=5):
        # Job notifications are hints, not guaranteed delivery. Check the active
        # count after each event/deadline wait rather than trusting one message.
        deadline = time.monotonic()+timeout
        while True:
            accounting = ctypes.create_string_buffer(48)
            if not self.kernel.QueryInformationJobObject(self.job, 1, accounting, len(accounting), None):
                raise OSError(ctypes.get_last_error(), "Cannot verify owned job termination")
            if struct.unpack_from("I", accounting, 40)[0] == 0:
                self.tree_stopped = True
                return
            remaining = deadline-time.monotonic()
            if remaining <= 0: raise TimeoutError("Owned job still has active processes after termination")
            message, key, process_id = ctypes.c_ulong(), ctypes.c_size_t(), ctypes.c_void_p()
            received = self.kernel.GetQueuedCompletionStatus(self.completion_port, ctypes.byref(message), ctypes.byref(key), ctypes.byref(process_id), min(1000, max(1, int(remaining*1000))))
            if not received and ctypes.get_last_error() != 258:
                raise OSError(ctypes.get_last_error(), "Owned job completion wait failed")

    def close(self):
        with self.close_lock:
            process = self.process
            if process is None: return
            try:
                if self.job and self.job_assigned:
                    if not self.kernel.TerminateJobObject(self.job, 1):
                        raise OSError(ctypes.get_last_error(), "Cannot terminate owned process job")
                    self._wait_job_empty()
                elif os.name != "nt":
                    try: os.killpg(process.pid, signal.SIGKILL)
                    except ProcessLookupError: pass
                if process.poll() is None:
                    process.kill()
                process.wait(timeout=5)
                # Once every writer in the owned tree is gone, readers receive EOF.
                # Join them before closing their streams or returning to log owner.
                for reader in self.readers:
                    if reader.ident is not None and reader is not threading.current_thread():
                        reader.join(timeout=5)
                        if reader.is_alive(): raise RuntimeError("Owned stdout reader did not finish after process-tree exit")
            finally:
                if self.job:
                    self.kernel.CloseHandle(self.job);self.job = None
                if self.completion_port:
                    self.kernel.CloseHandle(self.completion_port);self.completion_port = None
                if process.stdin:
                    try: process.stdin.close()
                    except OSError: pass
                if process.stdout: process.stdout.close()
                self.process = None

    def __enter__(self): return self
    def __exit__(self, *args): self.close()


def check_vectors(vectors, expected, dimension=256, truncate=False):
    if not isinstance(vectors, list) or len(vectors) != expected: raise ValueError("Embedding response count mismatch")
    normalized = []
    for vector in vectors:
        if not isinstance(vector, list) or (len(vector) < dimension if truncate else len(vector) != dimension): raise ValueError("Embedding dimension mismatch")
        if not all(type(x) in (float, int) and math.isfinite(x) for x in vector): raise ValueError("Non-finite embedding")
        vector = vector[:dimension]
        norm = math.sqrt(sum(x*x for x in vector))
        if norm < 1e-12: raise ValueError("Zero embedding")
        normalized.append([x/norm for x in vector])
    return normalized


class TorchBackend:
    def __init__(self, args, log):
        lock = args.worker.with_name("model-lock.json")
        performance = getattr(args, "performance", "standard")
        if performance not in ("standard", "maximum"): raise ValueError("Unknown worker performance mode")
        self.profile = {"backend": "pytorch-fp32", "device_requested": args.torch_device, "performance_requested": performance, "worker_sha256": sha_file(args.worker), "model_lock": json.loads(lock.read_text(encoding="utf-8")), "model_lock_sha256": sha_file(lock), "normalization": "first256-l2", "precision": "float32", "input_format": "exact prepared document input; kind=document; no added prefix"}
        env = {**os.environ, "PYTHONUTF8": "1", "PYTHONIOENCODING": "utf-8", "SCOUT_DEVICE": args.torch_device, "SCOUT_THREADS": "4", "SCOUT_PERFORMANCE": performance, "SCOUT_OWNER_PID": str(os.getpid()), "HF_HUB_OFFLINE": "1", "TRANSFORMERS_OFFLINE": "1", "TOKENIZERS_PARALLELISM": "false"}
        self.scope = ProcessScope([str(args.python), "-u", str(args.worker)], log, env, True)
        self.timeout = args.timeout
        self.responses = queue.Queue()
        self.sequence = 0
        stdout = self.scope.process.stdout
        def reader():
            try:
                for line in stdout:
                    if not line.strip(): continue
                    response = json.loads(line)
                    if not isinstance(response, dict): raise ValueError("Worker stdout JSON must be an object")
                    self.responses.put(response)
            except UnicodeError:
                self.responses.put(RuntimeError("Worker stdout is not valid UTF-8; protocol interrupted"))
            except (json.JSONDecodeError, ValueError):
                self.responses.put(RuntimeError("Worker stdout is not valid JSON-object protocol; diagnostics must use stderr"))
            except OSError:
                self.responses.put(RuntimeError("Worker stdout read failed; protocol interrupted"))
            finally: self.responses.put(None)
        self.reader = threading.Thread(target=reader, daemon=True)
        self.scope.register_reader(self.reader)
        try: self.reader.start()
        except BaseException:
            self.scope.close();raise

    def embed(self, texts):
        self.sequence += 1
        request = {"op": "embed", "kind": "document", "texts": texts, "id": self.sequence}
        self.scope.process.stdin.write(json.dumps(request, ensure_ascii=False)+"\n");self.scope.process.stdin.flush()
        deadline = time.monotonic()+self.timeout
        while True:
            try: response = self.responses.get(timeout=max(.01, deadline-time.monotonic()))
            except queue.Empty: raise TimeoutError("Worker response deadline")
            if isinstance(response, Exception):
                self.close()
                raise response
            if response is None: raise RuntimeError("Worker ended before reply")
            if response.get("id") != self.sequence:
                if time.monotonic() > deadline: raise TimeoutError("Worker event deadline")
                continue
            if not response.get("ok"): raise RuntimeError(response.get("error", "Worker error"))
            check_vectors(response.get("vectors"), len(texts))
            expected = self.profile.get("effective_profile")
            if expected is not None and response.get("profile") != expected: raise ValueError("Worker profile changed")
            self.profile["effective_profile"] = response.get("profile")
            self.profile["effective_device"] = response.get("device")
            if response.get("device") != self.profile["device_requested"]: raise ValueError("Worker did not use requested device")
            return {key: value for key, value in response.items() if key != "vectors"}

    def close(self):
        self.scope.close()


def verify_bundle(server, archive, expected):
    if sha_file(archive) != expected: raise ValueError("Native bundle SHA256 mismatch")
    server = Path(server).resolve(strict=True)
    matched = False
    with zipfile.ZipFile(archive) as zipped:
        for entry in zipped.infolist():
            if entry.is_dir(): continue
            name = Path(entry.filename.replace("\\", "/"))
            if name.is_absolute() or ".." in name.parts: raise ValueError("Invalid archive path")
            # Official bundles have server/DLL files at archive root.
            target = server.parent / name
            if not target.is_file(): raise ValueError("Missing verified bundle member: "+entry.filename)
            with zipped.open(entry) as stream:
                expected_file = hashlib.file_digest(stream, "sha256").hexdigest()
            if sha_file(target) != expected_file: raise ValueError("Extracted bundle differs: "+entry.filename)
            matched |= target.resolve() == server
    if not matched: raise ValueError("Server does not belong to verified archive")


class LlamaBackend:
    def __init__(self, args, log):
        if sha_file(args.model) != args.model_sha256: raise ValueError("GGUF SHA256 mismatch")
        verify_bundle(args.server, args.bundle_zip, args.bundle_sha256)
        with socket.socket() as reserved:
            reserved.bind(("127.0.0.1", 0));port = reserved.getsockname()[1]
        self.url = f"http://127.0.0.1:{port}"
        self.opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
        self.timeout = args.timeout
        command = [str(args.server), "-m", str(args.model), "--host", "127.0.0.1", "--port", str(port), "--embeddings", "--no-webui", "--device", args.native_device, "-ngl", native_gpu_layers(args.native_device), "-c", str(args.context), "-b", str(args.context), "-ub", str(args.context), "-np", "1"]
        self.scope = ProcessScope(command, log)
        self.profile = {"backend": "llama.cpp", "device_requested": args.native_device, "server_sha256": sha_file(args.server), "bundle_sha256": args.bundle_sha256, "model_sha256": args.model_sha256, "model": args.model.name, "precision": "Q8_0 (pinned GGUF)", "normalization": "first256-l2", "input_format": "exact prepared document input; no added prefix", "context": args.context, "command": command}
        deadline = time.monotonic()+args.timeout
        try:
            while True:
                if self.scope.process.poll() is not None: raise RuntimeError("Native server exited during load")
                try:
                    if self.request("/health").get("status") == "ok": break
                except (OSError, TimeoutError): pass
                if time.monotonic() > deadline: raise TimeoutError("Native server health deadline")
                time.sleep(.2)
        except BaseException:
            self.close();raise

    def request(self, route, body=None):
        data = None if body is None else json.dumps(body, ensure_ascii=False).encode("utf-8")
        request = urllib.request.Request(self.url+route, data=data, headers={"Content-Type": "application/json"})
        with self.opener.open(request, timeout=self.timeout) as response: return json.load(response)

    def embed(self, texts):
        result = self.request("/v1/embeddings", {"input": texts, "encoding_format": "float"})
        data = result.get("data", [])
        if sorted(row.get("index") for row in data) != list(range(len(texts))): raise ValueError("Invalid native response indices")
        check_vectors([row["embedding"] for row in sorted(data, key=lambda row: row["index"])], len(texts), truncate=True)
        usage = result.get("usage", {})
        tokens = usage.get("prompt_tokens")
        if tokens is not None and (type(tokens) is not int or tokens < 0): raise ValueError("Invalid reported token usage")
        return {"reported_prompt_tokens": tokens, "reported_usage": usage}

    def close(self): self.scope.close()


def native_gpu_layers(device):
    """llama.cpp's explicit CPU-only device must also disable GPU offload."""
    return "0" if device.strip().casefold() == "none" else "99"


def run_measurements(backend, corpus, repetitions=3, batch_sizes=(1,), progress=None):
    if repetitions < 3 or not batch_sizes or any(type(size) is not int or not 1 <= size <= 8 for size in batch_sizes) or len(set(batch_sizes)) != len(batch_sizes):
        raise ValueError("At least 3 repetitions; unique batch sizes 1..8")
    progress = progress or (lambda event: None)
    progress({"event": "warmup-start", "inputs": 1})
    cold_start = time.perf_counter()
    cold = backend.embed([corpus["fragments"][0]["input"]])
    cold_wall = (time.perf_counter()-cold_start)*1000
    progress({"event": "warmup-complete", "wall_ms": cold_wall})
    rows = []
    for batch_size in batch_sizes:
        for repetition in range(repetitions):
            completed = 0
            checkpoint = 0
            repetition_started = time.perf_counter()
            progress({"event": "repetition-start", "batch_size": batch_size, "repetition": repetition, "total_inputs": len(corpus["fragments"])})
            for offset in range(0, len(corpus["fragments"]), batch_size):
                batch = corpus["fragments"][offset:offset+batch_size]
                started = time.perf_counter()
                metadata = backend.embed([row["input"] for row in batch])
                elapsed = (time.perf_counter()-started)*1000
                rows.append({"batch_size_requested": batch_size, "actual_inputs": len(batch), "repetition": repetition, "input_sha256": [row["input_sha256"] for row in batch], "types": [row["type"] for row in batch], "characters": sum(len(row["input"]) for row in batch), "utf8_bytes": sum(len(row["input"].encode("utf-8")) for row in batch), "wall_ms": elapsed, "tokens_per_second": metadata["reported_prompt_tokens"]/(elapsed/1000) if metadata.get("reported_prompt_tokens") else None, "metadata": metadata})
                completed += len(batch)
                if completed//16 > checkpoint or completed == len(corpus["fragments"]):
                    checkpoint = completed//16
                    progress({"event": "progress", "batch_size": batch_size, "repetition": repetition, "completed_inputs": completed, "total_inputs": len(corpus["fragments"]), "elapsed_ms": (time.perf_counter()-repetition_started)*1000})
            progress({"event": "repetition-complete", "batch_size": batch_size, "repetition": repetition, "inputs": completed, "wall_ms": (time.perf_counter()-repetition_started)*1000})
    summaries = []
    for batch_size in batch_sizes:
        for repetition in range(repetitions):
            selected = [row for row in rows if row["batch_size_requested"] == batch_size and row["repetition"] == repetition]
            duration = sum(row["wall_ms"] for row in selected)/1000
            tokens = [row["metadata"].get("reported_prompt_tokens") for row in selected]
            encode = [row["metadata"].get("encode_ms") for row in selected]
            summaries.append({"batch_size_requested": batch_size, "repetition": repetition, "requests": len(selected), "inputs": sum(row["actual_inputs"] for row in selected), "tuning_requests_included": sum(bool(row["metadata"].get("tuning_performed")) for row in selected), "wall_ms": duration*1000, "reported_encode_ms": sum(encode) if all(value is not None for value in encode) else None, "request_p50_ms": percentile([row["wall_ms"] for row in selected], 50), "request_p95_ms": percentile([row["wall_ms"] for row in selected], 95), "inputs_per_second": sum(row["actual_inputs"] for row in selected)/duration, "utf8_bytes_per_second": sum(row["utf8_bytes"] for row in selected)/duration, "reported_tokens_per_second": sum(tokens)/duration if all(value is not None for value in tokens) else None})
    return {"cold_first_request_wall_ms": cold_wall, "cold_first_request_metadata": cold, "warmup_policy": "first actual corpus input once, excluded from warm repeats; cold includes model load only if backend loads lazily", "calibration_policy": "Any calibration during repeated requests remains included in wall/encode and raw rows; no tuning request or outlier is discarded", "summaries": summaries, "requests": rows, "per_type_single_input": {kind: {"requests": len(selected := [r for r in rows if r["actual_inputs"] == 1 and r["types"] == [kind]]), "wall_ms": sum(r["wall_ms"] for r in selected), "characters": sum(r["characters"] for r in selected)} for kind in sorted({r["type"] for r in corpus["fragments"]})}}


def percentile(values, percent):
    ordered = sorted(values)
    index = (len(ordered)-1)*percent/100
    lo, hi = math.floor(index), math.ceil(index)
    return ordered[lo]+(ordered[hi]-ordered[lo])*(index-lo)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--corpus", type=Path, required=True)
    parser.add_argument("--backend", choices=("torch", "llama"), required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--repetitions", type=int, default=3)
    parser.add_argument("--batch-sizes", type=int, nargs="+", default=[1])
    parser.add_argument("--timeout", type=float, default=180)
    parser.add_argument("--python", type=Path)
    parser.add_argument("--worker", type=Path, default=ROOT/"semantic/embedding_worker.py")
    parser.add_argument("--torch-device", choices=("cpu", "cuda"), default="cuda")
    parser.add_argument("--performance", choices=("standard", "maximum"), default="standard")
    parser.add_argument("--server", type=Path, default=ROOT/".evaluation/llama-b11671-vulkan/llama-server.exe")
    parser.add_argument("--model", type=Path, default=ROOT/".evaluation/embeddinggemma-2-Q8_0.gguf")
    parser.add_argument("--bundle-zip", type=Path, default=ROOT/".evaluation/llama-b11671-bin-win-vulkan-x64.zip")
    parser.add_argument("--bundle-sha256", default=BUNDLE_SHA256)
    parser.add_argument("--model-sha256", default=MODEL_SHA256)
    parser.add_argument("--native-device", default="Vulkan1")
    parser.add_argument("--context", type=int, default=4096)
    args = parser.parse_args()
    if args.backend == "torch" and args.python is None: parser.error("Torch requires an explicit --python interpreter")
    if args.out.exists(): parser.error("Output already exists; select a fresh path")
    corpus = json.loads(args.corpus.read_text(encoding="utf-8"));validate_corpus(corpus)
    kinds = sorted({row["type"] for row in corpus["fragments"]})
    composition = {kind: {"fragments": len(selected := [row for row in corpus["fragments"] if row["type"] == kind]), "documents": len({row["source_id"] for row in selected}), "extensions": sorted({row["extension"] for row in selected}), "input_characters_min": min(len(row["input"]) for row in selected), "input_characters_max": max(len(row["input"]) for row in selected), "input_utf8_bytes": sum(len(row["input"].encode("utf-8")) for row in selected)} for kind in kinds}
    report = {"schema_version": 1, "corpus_sha256": corpus["corpus_sha256"], "corpus_composition": composition, "quality_claim": "Real extracted inputs, no human qrels: throughput only, no relevance or equivalence claim.", "memory_note": "PyTorch allocator GPU metrics, when present, are not comparable with native process/driver memory; this runner does not claim equivalent memory measurements.", "clock": "monotonic perf_counter", "backend": args.backend, "environment_start": environment_snapshot()}
    backend = None
    try:
        with args.out.with_suffix(".log").open("x", encoding="utf-8") as log:
            try:
                started = time.perf_counter()
                print(json.dumps({"event": "backend-start", "backend": args.backend}), file=sys.stderr, flush=True)
                backend = TorchBackend(args, log) if args.backend == "torch" else LlamaBackend(args, log)
                report["startup_ms"] = (time.perf_counter()-started)*1000
                report["startup_scope"] = "process creation and, for native, artifact verification plus model load and health; torch model loads lazily in first request"
                report["measurements"] = run_measurements(backend, corpus, args.repetitions, tuple(args.batch_sizes), lambda event: print(json.dumps(event), file=sys.stderr, flush=True))
                report["startup_plus_first_request_ms"] = report["startup_ms"]+report["measurements"]["cold_first_request_wall_ms"]
                report["profile"] = backend.profile
                report["status"] = "complete"
            finally:
                # The log owner remains open until the whole tree and its readers
                # have stopped. Closing Popen's root alone is not that guarantee.
                if backend is not None: backend.close()
    except BaseException as error:
        report["status"] = "failed";report["error"] = f"{type(error).__name__}: {error}"
        raise
    finally:
        report["environment_end"] = environment_snapshot()
        with args.out.open("x", encoding="utf-8") as output: json.dump(report, output, ensure_ascii=False, indent=2, allow_nan=False)


if __name__ == "__main__": main()
