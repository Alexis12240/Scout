"""Bounded Windows smoke test of an explicit Scout bundle; never opens user data.

Example: python tools/Test-ScoutBundledRuntime.py --application C:\\Scout\\payload\\Scout.exe
         --output C:\\ScoutEvidence\\runtime-01
The output directory must be new. Only owned processes and synthetic/source fixtures
are used. CPU embeddings preserve the existing 768-native/256-first-L2 contract.
"""
import argparse
import base64
import datetime
import hashlib
import json
import math
import os
from pathlib import Path, PurePosixPath
import re
import struct
import subprocess
import sys
import threading
import time
import wave
import zipfile

MAX_FRAME = 24 * 1024 * 1024
MAX_MANIFEST = 4 * 1024 * 1024


def reject_links(path):
    path = Path(os.path.abspath(path))
    for item in (*reversed(path.parents), path):
        try:
            stat = item.stat(follow_symlinks=False)
        except FileNotFoundError:
            continue
        if item.is_symlink() or getattr(stat, "st_file_attributes", 0) & 0x400:
            raise ValueError("Fixture/bundle path traverses a link: " + str(item))
    return path


def relative(root, name):
    if not isinstance(name, str):
        raise ValueError("Manifest dependency path is not a string")
    parts = name.replace("\\", "/").split("/")
    if not parts or any(p in ("", ".", "..") or ":" in p or any(ord(c) < 32 for c in p) for p in parts):
        raise ValueError("Invalid relative bundle path: " + name)
    return reject_links(root.joinpath(*parts))


def read_json(path):
    reject_links(path)
    if path.stat().st_size > MAX_MANIFEST:
        raise ValueError("Manifest exceeds the bounded metadata budget")
    return json.loads(path.read_text(encoding="utf-8-sig"))


def sha256(path):
    reject_links(path)
    before = path.stat()
    if getattr(before, "st_file_attributes", 0) & (0x1000 | 0x40000 | 0x400000):
        raise ValueError("Offline/recall artifact is not a local bundle file: " + str(path))
    with path.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    after = path.stat()
    if (before.st_size, before.st_mtime_ns, before.st_ino) != (after.st_size, after.st_mtime_ns, after.st_ino):
        raise ValueError("Artifact changed during verification: " + str(path))
    return digest


class Bundle:
    def __init__(self, application):
        self.application = reject_links(application)
        self.base = self.application.parent
        self.runtime = relative(self.base, "runtime")
        lock = read_json(relative(self.base, "runtime-lock.json"))
        manifest = read_json(relative(self.runtime, "scout-runtime.json"))
        inventory = read_json(relative(self.runtime, "runtime-inventory.json"))
        if any(item.get("SchemaVersion") != 1 for item in (lock, manifest, inventory)):
            raise ValueError("Unsupported bundle/runtime lock schema")
        self.assets = lock["Assets"]
        required = {"llama", "model", "projector", "poppler", "ffmpeg", "ffprobe", "whisper", "speech_model", "speech_vad"}
        sources = inventory["Sources"]
        for key in required:
            if key not in sources:
                raise ValueError("Runtime inventory missing required asset: " + key)
        for key, shipped in sources.items():
            asset = self.assets.get(key)
            if asset is None or shipped.get("File") != asset.get("File") or shipped.get("Sha256", "").lower() != asset.get("Sha256", "").lower():
                raise ValueError("Runtime inventory does not match pinned lock: " + key)
        self.server = relative(self.runtime, manifest["RuntimePath"])
        self.model = relative(self.runtime, manifest["ModelPath"])
        self.verified = {}

    def verify(self, path, expected):
        if not isinstance(expected, str) or re.fullmatch(r"[0-9a-fA-F]{64}", expected) is None:
            raise ValueError("Missing/invalid pinned hash: " + str(path))
        digest = self.verified.get(path)
        if digest is None:
            digest = sha256(path)
            self.verified[path] = digest
        if digest != expected.lower():
            raise ValueError("Pinned hash mismatch: " + str(path))
        return {"Path": str(path), "Sha256": digest}

    def archive(self, key, path):
        self.verify(path, self.assets[key]["Sha256"])
        return zipfile.ZipFile(path)

    def member(self, archive, entry, path):
        infos = [i for i in archive.infolist() if i.filename == entry]
        if len(infos) != 1 or infos[0].is_dir():
            raise ValueError("Missing/ambiguous pinned archive member: " + entry)
        with archive.open(infos[0]) as stream:
            expected = hashlib.file_digest(stream, "sha256").hexdigest()
        return self.verify(path, expected)

    def options(self):
        archive_path = relative(self.runtime, self.assets["llama"]["File"])
        with self.archive("llama", archive_path) as archive:
            names = [i.filename for i in archive.infolist() if i.filename.lower().endswith(".dll")]
            if not names or any("/" in n or "\\" in n or ":" in n for n in names) or len({n.lower() for n in names}) != len(names):
                raise ValueError("Unexpected DLL layout in pinned llama distribution")
            extras = {p.name.lower() for p in self.server.parent.glob("*.dll")} - {n.lower() for n in names}
            if extras:
                raise ValueError("Runtime has DLLs outside the pinned archive: " + ", ".join(sorted(extras)))
            server = self.member(archive, self.server.name, self.server)
            dependencies = [self.member(archive, name, relative(self.server.parent, name)) for name in names]
        model = self.verify(self.model, self.assets["model"]["Sha256"])
        projector = self.verify(relative(self.model.parent, self.assets["projector"]["File"]), self.assets["projector"]["Sha256"])
        return {"Server": server, "Model": model, "Projector": projector, "RuntimeDependencies": dependencies,
                "Device": "none", "ProjectorDevice": "none", "NativeDimension": 768, "ContextTokens": 4096,
                "BatchTokens": 4096, "Threads": 4, "Quantization": "Q8_0"}

    def media_tools(self):
        manifest = read_json(relative(self.model.parent, "media-tools.json"))
        tools = {}
        for key, lock in (("Ffmpeg", "ffmpeg"), ("Ffprobe", "ffprobe")):
            item = manifest[key]
            if item["Sha256"].lower() != self.assets[lock]["Sha256"].lower():
                raise ValueError("Media manifest contradicts runtime lock: " + key)
            path = relative(self.model.parent, item["Path"])
            self.verify(path, item["Sha256"])
            tools[key] = path
        pdf = manifest["Pdf"]
        archive_path = relative(self.runtime, "archives/" + self.assets["poppler"]["File"])
        with self.archive("poppler", archive_path) as archive:
            for key in ("Rasterizer", "Info"):
                item = pdf[key]
                path = relative(self.model.parent, item["Path"])
                artifact = self.member(archive, path.relative_to(self.runtime / "pdf").as_posix(), path)
                if artifact["Sha256"] != item["Sha256"].lower():
                    raise ValueError("PDF executable manifest contradicts pinned archive")
                tools[key] = path
            for name, digest in pdf["Libraries"].items():
                if PurePosixPath(name).name != name or "\\" in name or ":" in name:
                    raise ValueError("Invalid PDF library name")
                path = relative(tools["Rasterizer"].parent, name)
                artifact = self.member(archive, path.relative_to(self.runtime / "pdf").as_posix(), path)
                if artifact["Sha256"] != digest.lower():
                    raise ValueError("PDF library manifest contradicts pinned archive")
        speech = read_json(relative(self.model.parent, "speech-tools.json"))
        whisper = relative(self.model.parent, speech["Whisper"]["Path"])
        archive_path = relative(self.runtime, "archives/" + self.assets["whisper"]["File"])
        with self.archive("whisper", archive_path) as archive:
            artifact = self.member(archive, whisper.relative_to(self.runtime / "speech").as_posix(), whisper)
            if artifact["Sha256"] != speech["Whisper"]["Sha256"].lower():
                raise ValueError("Speech executable manifest contradicts pinned archive")
            for name, digest in speech["Dependencies"].items():
                path = relative(whisper.parent, name)
                artifact = self.member(archive, path.relative_to(self.runtime / "speech").as_posix(), path)
                if artifact["Sha256"] != digest.lower():
                    raise ValueError("Speech library manifest contradicts pinned archive")
        speech_model = relative(self.model.parent, speech["Model"]["Path"])
        if speech["Model"]["Sha256"].lower() != self.assets["speech_model"]["Sha256"].lower():
            raise ValueError("Speech model manifest contradicts runtime lock")
        self.verify(speech_model, speech["Model"]["Sha256"])
        tools["Whisper"] = whisper
        return tools


def profiles(options):
    runtime = options["Server"]["Sha256"] + "".join(sorted("|" + Path(d["Path"]).name + ":" + d["Sha256"] for d in options["RuntimeDependencies"]))
    runtime_hash = hashlib.sha256(runtime.encode()).hexdigest()
    policy = "text|document=title-text-v1|query=search-result-v1|code-query=code-retrieval-v1|first256-l2|native=768|pooling=mean|ctx=4096|batch=4096|http-batch=1|token-preflight=special-true-reserve8|chunk=3000-350|v2"
    base = "llama.cpp-experimental|gguf:" + options["Model"]["Sha256"] + "|runtime:" + runtime_hash + "|Q8_0|" + policy
    return {"text": base + "|ipc-b11671-v2|chunk=1600-256|title=document-name", "image": base + "|media-v1|mmproj:" + options["Projector"]["Sha256"] + "|image-tokens=70-280|marker-only|first256-l2"}


def vector_summary(response):
    vectors = response.get("Vectors")
    if not isinstance(vectors, list) or len(vectors) != 1 or not isinstance(vectors[0], list) or len(vectors[0]) != 256:
        raise ValueError("Native response must contain exactly one 256-dimensional vector")
    vector = vectors[0]
    if any(isinstance(n, bool) or not isinstance(n, (int, float)) or not math.isfinite(n) for n in vector):
        raise ValueError("Native vector contains a nonfinite or invalid value")
    norm = math.sqrt(math.fsum(n * n for n in vector))
    if not math.isfinite(norm) or abs(norm - 1) > 0.001:
        raise ValueError("Native vector does not satisfy the existing L2 contract: " + str(norm))
    return {"dimension": len(vector), "all_finite": True, "l2_norm": norm,
            "float32_sha256": hashlib.sha256(struct.pack("<256f", *vector)).hexdigest()}


def remaining(deadline, maximum=20):
    value = min(maximum, deadline - time.monotonic())
    if value <= 0:
        raise TimeoutError("The bounded runtime smoke-test deadline expired")
    return value


def read_exact(stream, count):
    output = bytearray()
    while len(output) < count:
        chunk = stream.read(count - len(output))
        if not chunk:
            raise EOFError("Owned worker closed its IPC response before a complete frame")
        output.extend(chunk)
    return bytes(output)


def run_worker(application, options, image, output, env, deadline, stages):
    with (output / "native-worker.stderr.log").open("wb") as log:
        process = subprocess.Popen([str(application), "--native-embedding-worker"], cwd=output,
                                   env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=log,
                                   creationflags=subprocess.CREATE_NO_WINDOW)
        def retire_owned_worker():
            try:
                if process.poll() is None:
                    process.kill()
            except OSError:
                pass  # The owned process may have exited between the poll and kill.
        watchdog = threading.Timer(remaining(deadline, 180), retire_owned_worker)
        watchdog.daemon = True
        watchdog.start()
        try:
            def exchange(name, request):
                started = time.monotonic()
                body = json.dumps(request, allow_nan=False).encode()
                if not 0 < len(body) <= MAX_FRAME:
                    raise ValueError("IPC request exceeds production frame limit")
                process.stdin.write(struct.pack("<i", len(body)) + body)
                process.stdin.flush()
                size = struct.unpack("<i", read_exact(process.stdout, 4))[0]
                if not 0 < size <= MAX_FRAME:
                    raise ValueError("IPC response exceeds production frame limit")
                response = json.loads(read_exact(process.stdout, size))
                if response.get("Version") != 1 or response.get("Error") is not None:
                    raise ValueError("Native worker rejected " + name + ": " + str(response.get("Error")))
                return response, round((time.monotonic() - started) * 1000, 3)
            _, elapsed = exchange("initialize", {"Version": 1, "Operation": "initialize", "Options": options})
            stages.append({"name": "native_initialize", "passed": True, "elapsed_ms": elapsed, "owned_pid": process.pid})
            response, elapsed = exchange("text", {"Version": 1, "Operation": "text", "Texts": ["task: search result | query: archivos de audio y documentos de ingeniería"]})
            stages.append({"name": "native_text", "passed": True, "elapsed_ms": elapsed, **vector_summary(response)})
            response, elapsed = exchange("image", {"Version": 1, "Operation": "media", "Media": base64.b64encode(image.read_bytes()).decode()})
            stages.append({"name": "native_image", "passed": True, "elapsed_ms": elapsed, **vector_summary(response)})
        finally:
            try:
                process.stdin.close()
                process.wait(timeout=min(5, max(0.1, deadline - time.monotonic())))
            except (OSError, subprocess.TimeoutExpired):
                if process.poll() is None:
                    process.kill()
                process.wait(timeout=5)
            finally:
                watchdog.cancel()
                process.stdout.close()
            stages.append({"name": "owned_worker_retired", "passed": process.poll() is not None, "exit_code": process.returncode})
        if process.returncode != 0:
            raise RuntimeError("Owned native worker did not complete a clean exit: " + str(process.returncode))


def make_pdf(path):
    content = b"BT /F1 12 Tf 16 72 Td (Scout synthetic smoke) Tj ET"
    objects = [b"<< /Type /Catalog /Pages 2 0 R >>", b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
               b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 144 144] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
               b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
               b"<< /Length " + str(len(content)).encode() + b" >>\nstream\n" + content + b"\nendstream"]
    data = bytearray(b"%PDF-1.4\n"); offsets = [0]
    for i, obj in enumerate(objects, 1):
        offsets.append(len(data)); data.extend(str(i).encode() + b" 0 obj\n" + obj + b"\nendobj\n")
    start = len(data); data.extend(b"xref\n0 6\n0000000000 65535 f \n")
    for offset in offsets[1:]:
        data.extend(f"{offset:010d} 00000 n \n".encode())
    data.extend(b"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n" + str(start).encode() + b"\n%%EOF\n")
    path.write_bytes(data)


def run_media(tools, output, env, deadline, stages):
    def command(name, executable, args, allowed=(0,)):
        started = time.monotonic(); log_path = output / (name + ".log")
        with log_path.open("wb") as log:
            completed = subprocess.run([str(executable), *map(str, args)], cwd=output, env=env,
                                       stdout=log, stderr=subprocess.STDOUT, timeout=remaining(deadline),
                                       creationflags=subprocess.CREATE_NO_WINDOW)
        text = log_path.read_text(errors="replace")
        if completed.returncode not in allowed:
            raise RuntimeError(name + " failed with exit code " + str(completed.returncode))
        stages.append({"name": name, "passed": True, "exit_code": completed.returncode,
                       "elapsed_ms": round((time.monotonic() - started) * 1000, 3), "log": log_path.name})
        return text
    command("ffmpeg_version", tools["Ffmpeg"], ["-version"])
    command("ffprobe_version", tools["Ffprobe"], ["-version"])
    source = output / "synthetic.wav"; decoded = output / "decoded.wav"
    with wave.open(str(source), "wb") as audio:
        audio.setnchannels(1); audio.setsampwidth(2); audio.setframerate(16000); audio.writeframes(b"\0\0" * 1600)
    command("ffmpeg_synthetic_audio", tools["Ffmpeg"], ["-nostdin", "-v", "error", "-i", source, "-ac", "1", "-ar", "16000", decoded])
    metadata = command("ffprobe_synthetic_audio", tools["Ffprobe"], ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=codec_type,sample_rate,channels", "-of", "json", decoded])
    streams = json.loads(metadata).get("streams", [])
    if len(streams) != 1 or streams[0].get("codec_type") != "audio" or streams[0].get("channels") != 1 or streams[0].get("sample_rate") != "16000":
        raise ValueError("Synthetic audio decode/probe returned unexpected metadata")
    pdf = output / "synthetic.pdf"; make_pdf(pdf)
    info = command("pdfinfo_synthetic_pdf", tools["Info"], [pdf])
    if re.search(r"(?m)^Pages:\s+1\s*$", info) is None:
        raise ValueError("Synthetic PDF must report one page")
    prefix = output / "synthetic-render"
    command("pdftoppm_synthetic_pdf", tools["Rasterizer"], ["-f", "1", "-singlefile", "-scale-to", "128", "-png", pdf, prefix])
    png = prefix.with_suffix(".png").read_bytes()
    if not png.startswith(b"\x89PNG\r\n\x1a\n") or max(struct.unpack(">II", png[16:24])) != 128:
        raise ValueError("Synthetic PDF rasterization did not produce the expected bounded PNG")
    help_text = command("whisper_help", tools["Whisper"], ["--help"], allowed=(0, 1))
    if "usage" not in help_text.lower() or "whisper" not in help_text.lower():
        raise ValueError("Whisper help did not expose a usable CLI")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--application", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--image", type=Path, help="Explicit local PNG fixture; default is one source-owned brand PNG")
    parser.add_argument("--timeout", type=int, default=180, choices=range(10, 181), metavar="10..180")
    args = parser.parse_args()
    if os.name != "nt":
        parser.error("This acceptance smoke test requires physical Windows")
    if not args.application.is_absolute() or args.application.name.lower() != "scout.exe" or not args.application.is_file():
        parser.error("--application must identify an existing absolute Scout.exe")
    if not args.output.is_absolute() or args.output.exists():
        parser.error("--output must be a new absolute directory")
    application = reject_links(args.application); output = reject_links(args.output)
    if output.is_relative_to(application.parent):
        parser.error("Keep evidence outside the bundle being verified")
    output.mkdir(parents=True, exist_ok=False)
    deadline = time.monotonic() + args.timeout; started = time.monotonic()
    report = {"success": False, "captured_utc": datetime.datetime.now(datetime.timezone.utc).isoformat(),
              "application": str(application), "watchdog_seconds": args.timeout, "stages": [],
              "scope": "Pinned local bundle; owned native IPC worker on CPU and synthetic decoder fixtures; no user settings, indices or originals opened",
              "not_tested": ["GPU/Vulkan inference", "ASR recognition quality or long audio", "real-corpus relevance", "long-running stability", "installation/UAC or reboot", "mixed/scanned PDFs, OCR, video timeline"]}
    try:
        report["application_sha256"] = sha256(application)
        report["application_assembly_sha256"] = sha256(application.with_suffix(".dll"))
        bundle = Bundle(application); options = bundle.options(); tools = bundle.media_tools()
        report["verified_artifact_count"] = len(bundle.verified)
        report["expected_contract_profiles"] = profiles(options)
        report["native_dimension"] = 768; report["stored_dimension"] = 256; report["device"] = "CPU/none"
        image = args.image
        if image is None:
            candidates = sorted((Path(__file__).resolve().parents[1] / "src/Scout.App/Assets/Brand").glob("*.png"))
            if not candidates:
                raise ValueError("No source-owned PNG found; supply an explicit --image fixture")
            image = candidates[0]
        if not image.is_absolute():
            raise ValueError("--image fixture must be an absolute path")
        reject_links(image)
        if not 12 <= image.stat().st_size <= 4 * 1024 * 1024 or image.read_bytes()[:8] != b"\x89PNG\r\n\x1a\n":
            raise ValueError("Image fixture must be a local PNG within the 4 MiB smoke-test budget")
        report["image_fixture"] = {"path": str(image), "sha256": sha256(image)}
        env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("LLAMA_", "SCOUT_"))}
        for key in ("LOCALAPPDATA", "APPDATA", "TEMP", "TMP"):
            directory = output / ("isolated-" + key.lower()); directory.mkdir()
            env[key] = str(directory)
        env["PATH"] = os.pathsep.join([str(bundle.server.parent), str(application.parent),
                                      str(Path(os.environ["SystemRoot"]) / "System32"), os.environ["SystemRoot"]])
        report["stages"].append({"name": "pinned_bundle_integrity", "passed": True,
                                 "elapsed_ms": round((time.monotonic() - started) * 1000, 3)})
        run_worker(application, options, image, output, env, deadline, report["stages"])
        run_media(tools, output, env, deadline, report["stages"])
        report["success"] = True
    except Exception as error:
        report["error_type"] = type(error).__name__; report["error"] = str(error)
    finally:
        report["elapsed_seconds"] = round(time.monotonic() - started, 3)
        (output / "report.json").write_text(json.dumps(report, indent=2, allow_nan=False), encoding="utf-8")
    print(json.dumps(report, indent=2, allow_nan=False))
    return 0 if report["success"] else 1


if __name__ == "__main__":
    sys.exit(main())
