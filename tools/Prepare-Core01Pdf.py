"""Provision Scout's PDF reader from a pinned, independently identified release.

Does not change models, databases, settings or the running executable. The old
media manifest is retained next to its replacement for rollback.
"""
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parent.parent
VERSION = "26.09.0-0"
URL = f"https://github.com/oschwartz10612/poppler-windows/releases/download/v{VERSION}/Release-{VERSION}.zip"
# GitHub release asset digest, checked against the publisher's release API.
SHA256 = "7a6f256a0ddf7536182246a5733331bf4677cbcc34f4663774947ad34556c8d0"


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def prepare():
    manifest_path = ROOT / ".evaluation/media-tools.json"
    original = manifest_path.read_bytes()
    manifest = json.loads(original)
    target = ROOT / f".evaluation/tools/poppler-{VERSION}"
    target.mkdir(parents=True, exist_ok=True)
    archive = target.parent / f"poppler-{VERSION}.zip"
    if not archive.exists():
        temporary = archive.with_suffix(".partial")
        request = urllib.request.Request(URL, headers={"User-Agent": "Scout-development"})
        with urllib.request.urlopen(request, timeout=60) as response, temporary.open("wb") as stream:
            while chunk := response.read(1024 * 1024):
                stream.write(chunk)
        if digest(temporary) != SHA256:
            raise ValueError("PDF package SHA-256 mismatch; manifest unchanged")
        temporary.replace(archive)
    if digest(archive) != SHA256:
        raise ValueError("Cached PDF package SHA-256 mismatch; manifest unchanged")
    # Retain the whole release, including fonts/data and dependency licenses.
    # Re-running rejects drift rather than blessing local files with new hashes.
    with zipfile.ZipFile(archive) as package:
        for entry in package.infolist():
            relative = PurePosixPath(entry.filename)
            if relative.is_absolute() or any(part in ("..",) or ":" in part or "\\" in part for part in relative.parts):
                raise ValueError("Unsafe PDF package path")
            path = target.joinpath(*relative.parts)
            if not path.resolve().is_relative_to(target.resolve()):
                raise ValueError("PDF package path outside target")
            if entry.is_dir():
                path.mkdir(parents=True, exist_ok=True)
                continue
            data = package.read(entry)
            if path.exists():
                if digest(path) != hashlib.sha256(data).hexdigest():
                    raise ValueError(f"PDF runtime drift: {path.name}")
            else:
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(data)
    executables = list(target.glob("*/Library/bin/pdftoppm.exe"))
    if len(executables) != 1:
        raise ValueError("Unexpected PDF package layout")
    folder = executables[0].parent

    def artifact(name):
        path = folder / name
        return dict(Path=str(path), Sha256=digest(path), Build=f"Poppler Windows {VERSION}",
                    License="GPL-2.0-or-later; release licenses retained")

    manifest["Pdf"] = dict(Rasterizer=artifact("pdftoppm.exe"), Info=artifact("pdfinfo.exe"),
                           Libraries={p.name: digest(p) for p in sorted(folder.glob("*.dll"))})
    replacement = (json.dumps(manifest, indent=2) + "\n").encode("utf-8")
    if len(replacement) > 32768:
        raise ValueError("Media manifest exceeds Scout's loader bound")
    if original != replacement:
        backup = manifest_path.with_name("media-tools.before-owned-pdf.json")
        if not backup.exists():
            backup.write_bytes(original)
        # Refuse to overwrite another writer's changes during preparation.
        if manifest_path.read_bytes() != original:
            raise ValueError("Media manifest changed concurrently")
        temporary = manifest_path.with_suffix(".prepared")
        temporary.write_bytes(replacement)
        os.replace(temporary, manifest_path)
    print(json.dumps(dict(status="prepared", source=URL, archive_sha256=SHA256,
                          manifest=str(manifest_path), runtime=str(folder),
                          libraries=len(manifest["Pdf"]["Libraries"]))))


if __name__ == "__main__":
    prepare()
