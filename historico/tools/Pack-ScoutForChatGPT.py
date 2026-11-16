"""Package source and review context, excluding runtime/user data. No uploads."""
from pathlib import Path
import argparse, hashlib, json, os, zipfile

repo = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--output", type=Path, default=repo.parent / "entregas" / "Scout_Proyecto_ChatGPT.zip")
args = parser.parse_args()
output = args.output.resolve()
excluded = {"bin", "obj", "target", "__pycache__", "node_modules", ".git", ".evaluation", "app", "candidates"}
forbidden_extensions = {".exe", ".dll", ".gguf", ".safetensors", ".pt", ".pth", ".sqlite", ".db", ".zip", ".nupkg", ".pfx", ".pem", ".key", ".pyc"}
files = set()
for folder in ["src", "tests", "native", "semantic", "tools", "installer"]:
    for path in (repo / folder).rglob("*"):
        relative = path.relative_to(repo)
        if not path.is_file() or path.is_symlink() or any(part in excluded for part in relative.parts):
            continue
        if path.suffix.lower() in forbidden_extensions or path.name.lower() == "settings.json" or path.name.startswith(".env"):
            continue
        if any(part.startswith(".") for part in relative.parts):
            continue
        files.add(relative)
for path in repo.iterdir():
    if path.is_file() and (path.suffix.lower() in {".md", ".ps1", ".cmd", ".vbs", ".sln", ".props", ".targets"} or path.name == ".gitignore"):
        files.add(path.relative_to(repo))
for path in (repo / "docs").glob("*.md"):
    files.add(path.relative_to(repo))
for name in ["Scout_Arquitectura_Maestra.pdf", "main.tex", "SCOUT_GUIA_CODEX.md"]:
    path = repo / "docs" / "arquitectura-2026-10-18" / name
    if path.exists():
        files.add(path.relative_to(repo))
for path in (repo / "docs" / "qa-entrega-chatgpt").glob("*.json"):
    files.add(path.relative_to(repo))
manifest = []
output.parent.mkdir(parents=True, exist_ok=True)
temporary = output.with_suffix(".zip.tmp")
with zipfile.ZipFile(temporary, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
    for relative in sorted(files, key=lambda value: value.as_posix()):
        data = (repo / relative).read_bytes()
        name = "Scout/" + relative.as_posix()
        archive.writestr(name, data)
        manifest.append(dict(path=name, bytes=len(data), sha256=hashlib.sha256(data).hexdigest()))
    archive.writestr("Scout/LEER_PRIMERO_CHATGPT.md", (repo / "docs/HANDOFF_CHATGPT.md").read_bytes())
    archive.writestr("Scout/MANIFEST_SHA256.json", json.dumps(manifest, indent=2).encode("utf-8"))
with zipfile.ZipFile(temporary) as archive:
    assert archive.testzip() is None, "ZIP CRC check failed"
    assert all(not Path(name).is_absolute() and ".." not in Path(name).parts for name in archive.namelist())
    for entry in manifest:
        data = archive.read(entry["path"])
        assert len(data) == entry["bytes"] and hashlib.sha256(data).hexdigest() == entry["sha256"]
    assert archive.read("Scout/LEER_PRIMERO_CHATGPT.md") == (repo / "docs/HANDOFF_CHATGPT.md").read_bytes()
    assert all(Path(name).suffix.lower() not in forbidden_extensions for name in archive.namelist())
os.replace(temporary, output)
report = dict(zip=str(output), files=len(manifest)+2, bytes=output.stat().st_size, sha256=hashlib.sha256(output.read_bytes()).hexdigest(), crc_checked=True, content_hashes_checked=True)
print(json.dumps(report, indent=2))
