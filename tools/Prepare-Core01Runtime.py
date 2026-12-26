"""Stage an owned, relocatable Windows runtime from already downloaded pinned inputs.

No model is executed, no user profile is opened, and no source is removed. The CLI
always uses the versioned lock. It never learns trusted hashes from local binaries.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import shutil
import stat
import tarfile
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
LOCK = ROOT / "semantic/runtime-lock.json"
MAX_MANIFEST = 32768


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def write_json(path, data, bounded=True):
    encoded = (json.dumps(data, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    if bounded and len(encoded) > MAX_MANIFEST:
        raise ValueError("Manifest exceeds Scout's loader bound")
    path.write_bytes(encoded)


def relative_path(root, name):
    path = PurePosixPath(name)
    if (not name or path.is_absolute() or "\\" in name
            or any(part in ("", ".", "..") or ":" in part or any(ord(c) < 32 for c in part)
                   for part in name.split("/"))):
        raise ValueError("Unsafe runtime path")
    target = root.joinpath(*path.parts)
    if not target.resolve().is_relative_to(root.resolve()):
        raise ValueError("Runtime path escapes bundle")
    return target


def extract(archive, destination):
    """Retain the full verified distribution, including data, fonts and licenses."""
    with zipfile.ZipFile(archive) as package:
        entries = package.infolist()
        if len(entries) > 20000 or sum(entry.file_size for entry in entries) > 4 * 1024**3:
            raise ValueError("Runtime archive exceeds preparation limits")
        names = set()
        for entry in entries:
            name = entry.filename.rstrip("/") if entry.is_dir() else entry.filename
            target = relative_path(destination, name)
            if name.casefold() in names or stat.S_ISLNK(entry.external_attr >> 16):
                raise ValueError("Duplicate or linked runtime archive entry")
            names.add(name.casefold())
            if entry.is_dir():
                target.mkdir(parents=True, exist_ok=True)
            else:
                target.parent.mkdir(parents=True, exist_ok=True)
                with package.open(entry) as source, target.open("xb") as output:
                    shutil.copyfileobj(source, output)


def single(root, name):
    matches = list(root.rglob(name))
    if len(matches) != 1:
        raise ValueError(f"Unexpected archive layout: expected one {name}")
    return matches[0]


def prepare(inputs, destination, media=False, speech=False, *, lock=None):
    # Injectable lock supports offline synthetic tests; the CLI has no override.
    lock = lock if lock is not None else json.loads(LOCK.read_text(encoding="utf-8"))
    if lock.get("SchemaVersion") != 1:
        raise ValueError("Unsupported runtime lock")
    if speech and not media:
        raise ValueError("Speech requires the media bundle (FFmpeg)")
    destination = Path(destination).absolute()
    if destination.exists() or destination.is_symlink():
        raise ValueError("Destination already exists; verify it or prepare a separate staging directory")
    required = ["llama", "model", "projector"]
    if media:
        required += ["ffmpeg", "ffprobe", "poppler"]
    if speech:
        required += ["whisper", "speech_model"] + (["speech_vad"] if "speech_vad" in lock["Assets"] else [])
    assets = lock["Assets"]
    sources = {}
    for key in required:
        source = relative_path(Path(inputs), assets[key]["File"])
        if not source.is_file() or digest(source) != assets[key]["Sha256"].lower():
            raise ValueError(f"Missing or incompatible pinned input: {assets[key]['File']}")
        sources[key] = source
    if media and "pdfium" in assets:
        pdfium_input = relative_path(Path(inputs), assets["pdfium"]["File"])
        if pdfium_input.is_file():
            if digest(pdfium_input) != assets["pdfium"]["Sha256"].lower():
                raise ValueError(f"Missing or incompatible pinned input: {assets['pdfium']['File']}")
            required.append("pdfium")
            sources["pdfium"] = pdfium_input
    destination.parent.mkdir(parents=True, exist_ok=True)
    stage = Path(tempfile.mkdtemp(prefix=".scout-runtime-", dir=destination.parent))
    try:
        def copy(key, subdirectory=""):
            target = stage / subdirectory / assets[key]["File"]
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(sources[key], target)
            # Recheck the copy: an input changing during staging cannot be blessed.
            if digest(target) != assets[key]["Sha256"].lower():
                raise ValueError(f"Input changed during preparation: {key}")
            return target

        native_archive = copy("llama")
        native = stage / "llama-b11671-vulkan"
        extract(native_archive, native)
        server = single(native, "llama-server.exe")
        if server.parent != native or not (native / "llama.dll").is_file():
            raise ValueError("Unexpected llama.cpp layout")
        copy("model")
        copy("projector")

        def artifact(path, key):
            # Decoder profiles serialize hashes verbatim. Preserve the historical
            # FFmpeg manifest's casing so relocation alone does not re-embed media.
            sha = digest(path)
            if key in ("ffmpeg", "ffprobe"):
                sha = sha.upper()
            return dict(Path=path.relative_to(stage).as_posix(), Sha256=sha,
                        Build=assets[key]["Build"], License=assets[key]["License"])

        if media:
            ffmpeg = copy("ffmpeg", "ffmpeg")
            ffprobe = copy("ffprobe", "ffmpeg")
            pdf_archive = copy("poppler", "archives")
            pdf_root = stage / "pdf"
            extract(pdf_archive, pdf_root)
            rasterizer = single(pdf_root, "pdftoppm.exe")
            info = single(pdf_root, "pdfinfo.exe")
            if rasterizer.parent != info.parent:
                raise ValueError("Unexpected Poppler layout")
            write_json(stage / "media-tools.json", dict(
                Ffmpeg=artifact(ffmpeg, "ffmpeg"), Ffprobe=artifact(ffprobe, "ffprobe"),
                Pdf=dict(Rasterizer=artifact(rasterizer, "poppler"), Info=artifact(info, "poppler"),
                         Libraries={p.name: digest(p) for p in sorted(rasterizer.parent.glob("*.dll"))})))
        if "pdfium" in sources:
            pdfium_tgz = copy("pdfium", "archives")
            with tarfile.open(pdfium_tgz, "r:gz") as pkg:
                pdfium_member = next(
                    (m for m in pkg.getmembers()
                     if m.isfile() and PurePosixPath(m.name.replace("\\", "/")).name.lower() == "pdfium.dll"),
                    None,
                )
                if pdfium_member is None:
                    raise ValueError("Missing pdfium.dll in pdfium archive")
                with pkg.extractfile(pdfium_member) as src, (stage / "pdfium.dll").open("xb") as dst:
                    shutil.copyfileobj(src, dst)
            write_json(stage / "pdfium-manifest.json", dict(SchemaVersion=1, Sha256=digest(stage / "pdfium.dll")))
        if speech:
            archive = copy("whisper", "archives")
            extract(archive, stage / "speech")
            whisper = single(stage / "speech", "whisper-cli.exe")
            model = copy("speech_model", "speech-models")
            speech = dict(Whisper=artifact(whisper, "whisper"), Model=artifact(model, "speech_model"),
                          Dependencies={p.name: digest(p) for p in sorted(whisper.parent.glob("*.dll"))})
            if "speech_vad" in sources:
                # Voice activity: without it whisper turns music and noise into words.
                speech["Vad"] = artifact(copy("speech_vad", "speech-models"), "speech_vad")
            write_json(stage / "speech-tools.json", speech)
        write_json(stage / "scout-runtime.json", dict(SchemaVersion=1,
            RuntimePath=server.relative_to(stage).as_posix(), ModelPath=assets["model"]["File"]))
        # Record immutable source identities and every staged byte. This inventory is
        # a reproducibility/transfer check, not a signature or substitute for pinned verification.
        inventory = dict(SchemaVersion=1, Sources={key: assets[key] for key in required}, Files=[
            dict(Path=p.relative_to(stage).as_posix(), Bytes=p.stat().st_size, Sha256=digest(p))
            for p in sorted(stage.rglob("*")) if p.is_file()])
        write_json(stage / "runtime-inventory.json", inventory, bounded=False)
        verify(stage)
        os.rename(stage, destination)
    finally:
        if stage.exists():
            shutil.rmtree(stage)
    return destination


def verify_preview_semantic_runtime(bundle, *, lock=None):
    """Ensure a runtime folder contains the semantic engine binaries and weights
    required by LlamaPinnedRuntime (catching speech-only preview bundles)."""
    bundle = Path(bundle)
    lock = lock if lock is not None else json.loads(LOCK.read_text(encoding="utf-8"))
    manifest_path = bundle / "scout-runtime.json"
    if not manifest_path.is_file():
        raise ValueError("Missing semantic runtime manifest: scout-runtime.json")
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    if manifest.get("SchemaVersion") != 1:
        raise ValueError("Unsupported semantic runtime manifest")
    runtime_rel = manifest.get("RuntimePath")
    model_rel = manifest.get("ModelPath")
    if not runtime_rel or not model_rel:
        raise ValueError("Incomplete scout-runtime.json: missing RuntimePath or ModelPath")
    server = relative_path(bundle, runtime_rel)
    if not server.is_file() or not (server.parent / "llama.dll").is_file():
        raise ValueError(f"Missing semantic engine binary under {runtime_rel}")
    model = relative_path(bundle, model_rel)
    if not model.is_file():
        raise ValueError(f"Missing semantic embedding model: {model_rel}")
    projector_file = lock["Assets"]["projector"]["File"]
    projector = relative_path(bundle, projector_file)
    if not projector.is_file():
        raise ValueError(f"Missing semantic multimodal projector: {projector_file}")
    return True


def verify(bundle, *, lock=None):
    bundle = Path(bundle)
    inventory = json.loads((bundle / "runtime-inventory.json").read_text(encoding="utf-8"))
    if inventory.get("SchemaVersion") != 1:
        raise ValueError("Unsupported inventory")
    expected = {"runtime-inventory.json"}
    for item in inventory["Files"]:
        path = relative_path(bundle, item["Path"])
        if item["Path"].casefold() in {name.casefold() for name in expected}:
            raise ValueError("Duplicate inventory entry")
        expected.add(item["Path"])
        if (path.is_symlink() or not path.is_file() or path.stat().st_size != item["Bytes"]
                or digest(path) != item["Sha256"]):
            raise ValueError(f"Runtime file missing or changed: {item['Path']}")
    actual = set()
    for path in bundle.rglob("*"):
        if path.is_symlink():
            raise ValueError("Linked runtime entry")
        if path.is_file():
            actual.add(path.relative_to(bundle).as_posix())
    if actual != expected:
        raise ValueError("Runtime contains unlisted files")
    verify_preview_semantic_runtime(bundle, lock=lock)
    return len(inventory["Files"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    build = commands.add_parser("prepare")
    build.add_argument("--inputs", type=Path, required=True)
    build.add_argument("--destination", type=Path, required=True)
    build.add_argument("--with-media", action="store_true")
    build.add_argument("--with-speech", action="store_true")
    check = commands.add_parser("verify")
    check.add_argument("bundle", type=Path)
    args = parser.parse_args()
    if args.command == "prepare":
        print(prepare(args.inputs, args.destination, args.with_media, args.with_speech))
    else:
        print(f"Verified {verify(args.bundle)} runtime files")


if __name__ == "__main__":
    main()
