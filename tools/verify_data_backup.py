"""Verify backup hashes and restore databases into an isolated temporary folder.

Opens only restored copies with sqlite3. Does not instantiate Scout stores or
modify the source backup. No document text, queries or table contents are emitted.
"""
import argparse
from contextlib import closing
import hashlib
import json
from pathlib import Path
import shutil
import sqlite3
import tempfile


def verify(backup: Path, scratch: Path) -> dict:
    backup = backup.resolve(strict=True)
    scratch.mkdir(parents=True, exist_ok=True)
    manifest = json.loads((backup / "manifest.json").read_text(encoding="utf-8-sig"))
    if not isinstance(manifest, list) or not manifest:
        raise ValueError("Expected a nonempty backup manifest")
    names = set()
    for entry in manifest:
        name = entry["Name"]
        if not isinstance(name, str) or Path(name).name != name or name in names:
            raise ValueError("Invalid or duplicate backup filename")
        names.add(name)
        path = backup / name
        with path.open("rb") as stream:
            digest = hashlib.file_digest(stream, "sha256").hexdigest()
        if digest.upper() != entry["SHA256"].upper() or path.stat().st_size != entry["Bytes"]:
            raise ValueError("Backup hash or size mismatch")
    results = []
    for name in sorted(n for n in names if n.endswith(".sqlite")):
        # One DB at a time bounds scratch disk usage. Matching WAL is restored
        # before opening so recovery tests committed WAL data as well.
        with tempfile.TemporaryDirectory(prefix="scout-restore-", dir=scratch) as folder:
            restored = Path(folder) / name
            shutil.copyfile(backup / name, restored)
            if name + "-wal" in names:
                shutil.copyfile(backup / (name + "-wal"), str(restored) + "-wal")
            with closing(sqlite3.connect(restored)) as connection:
                integrity = [row[0] for row in connection.execute("PRAGMA integrity_check")]
                foreign_key_errors = len(connection.execute("PRAGMA foreign_key_check").fetchall())
                tables = connection.execute("SELECT count(*) FROM sqlite_master WHERE type='table'").fetchone()[0]
            if integrity != ["ok"] or foreign_key_errors:
                raise ValueError(f"Restored database validation failed: {name}")
            results.append({"name": name, "integrity": "ok", "foreign_key_errors": 0, "tables": tables})
            print(f"PASS restored {name}: integrity and foreign keys", flush=True)
    return {"version": 1, "hashes_verified": len(names), "restored_databases": results}


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("backup", type=Path)
    parser.add_argument("--scratch", required=True, type=Path)
    parser.add_argument("--report", required=True, type=Path)
    args = parser.parse_args()
    report = verify(args.backup, args.scratch)
    args.report.parent.mkdir(parents=True, exist_ok=True)
    args.report.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
