"""Explicit read-only sampling of already extracted text; never opens source documents."""
import argparse
import hashlib
import json
from pathlib import Path
import sqlite3
import time


def digest(text):
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def family(path):
    extension = Path(path).suffix.lower()
    if extension == ".pdf": return "pdf"
    if extension in (".docx", ".doc"): return "word"
    if extension in (".html", ".htm"): return "html"
    if extension in (".md", ".markdown"): return "markdown"
    if extension in (".json", ".jsonl"): return "json"
    if extension in (".py", ".cs", ".cpp", ".c", ".h", ".js", ".ts", ".tsx", ".java", ".rs", ".ino", ".m", ".ps1"): return "code"
    return "other"


def _round_robin(groups, sort_rows=True):
    keys = sorted(groups)
    if sort_rows:
        for rows in groups.values():
            rows.sort(key=lambda row: row["source_id"])
    position = 0
    while True:
        emitted = False
        for key in keys:
            if position < len(groups[key]):
                emitted = True
                yield groups[key][position]
        if not emitted: return
        position += 1


def sample(database, limit=96, documents=48, candidate_limit=5000, seed="scout-real-v1", allow_small=False, seconds=15):
    if not 48 <= limit <= 96 or not 24 <= documents <= 96 or not documents <= limit:
        raise ValueError("Use 48..96 fragments and 24..limit documents")
    if not 24 <= candidate_limit <= 10000 or not 1 <= seconds <= 60:
        raise ValueError("Candidate bound 24..10000; read deadline 1..60 seconds")
    path = Path(database).resolve(strict=True)
    connection = sqlite3.connect(path.as_uri() + "?mode=ro", uri=True, timeout=.5)
    deadline = time.monotonic() + seconds
    connection.set_progress_handler(lambda: int(time.monotonic() > deadline), 1000)
    candidates = []
    try:
        connection.execute("PRAGMA query_only=ON")
        connection.execute("BEGIN")
        tables = {row[0] for row in connection.execute("SELECT name FROM sqlite_master WHERE type='table'")}
        if {"semantic_documents", "semantic_chunks"} <= tables:
            source_kind = "semantic-complete"
            rows = connection.execute("SELECT path,title,signature,profile FROM semantic_documents ORDER BY path COLLATE NOCASE LIMIT ?", (candidate_limit,)).fetchall()
            for source_path, title, signature, profile in rows:
                if family(source_path) == "other": continue
                sizes = connection.execute("SELECT ordinal,length(text) FROM semantic_chunks WHERE path=? ORDER BY ordinal", (source_path,)).fetchall()
                sizes = [(ordinal, length) for ordinal, length in sizes if length and length > 20]
                if not sizes: continue
                try: source_bytes = int(signature.split(":")[1])
                except (ValueError, AttributeError, IndexError): source_bytes = None
                candidates.append({"_path": source_path, "title": title or "", "profile": profile, "signature_sha256": digest(signature or ""), "source_bytes": source_bytes, "lengths": sizes})
        elif "files" in tables:
            source_kind = "index-extracted-text"
            required = {"path", "name", "bytes", "body", "stamp"}
            if not required <= {row[1] for row in connection.execute("PRAGMA table_info(files)")}:
                raise ValueError("Unsupported files schema")
            rows = connection.execute("SELECT path,name,bytes,length(body),stamp FROM files WHERE length(body)>20 ORDER BY path COLLATE NOCASE LIMIT ?", (candidate_limit,)).fetchall()
            for source_path, title, size, length, stamp in rows:
                if family(source_path) == "other": continue
                # Match current character chunks exactly; their input formatter is unchanged.
                lengths = []
                for offset in range(0, length, 2650):
                    count = min(3000, length-offset);lengths.append((len(lengths), count))
                    if offset+count == length: break
                candidates.append({"_path": source_path, "title": title or "", "profile": None, "signature_sha256": digest(f"{stamp}:{size}"), "source_bytes": size, "lengths": lengths})
        else:
            raise ValueError("Expected semantic_documents/semantic_chunks or files tables")
        groups = {}
        for item in candidates:
            item["source_id"] = digest(seed + "\0" + item["_path"].casefold())
            item["type"] = family(item["_path"])
            item["extension"] = Path(item["_path"]).suffix.lower()
            item["text_characters"] = sum(length for _, length in item["lengths"])
            length_bin = "short" if item["text_characters"] < 3000 else "medium" if item["text_characters"] < 30000 else "long"
            size = item["source_bytes"]
            size_bin = "unknown" if size is None else "small" if size < 65536 else "medium" if size < 1048576 else "large"
            item["stratum"] = "/".join((item["type"], size_bin, length_bin))
            groups.setdefault(item["stratum"], []).append(item)
        # Type is the outer stratum, so many code size/length buckets cannot starve
        # a rarer PDF/Word/HTML family when the requested document count is small.
        by_type = {kind: list(_round_robin({key: rows for key, rows in groups.items() if key.startswith(kind+"/")})) for kind in sorted({item["type"] for item in candidates})}
        selected = list(_round_robin(by_type, sort_rows=False))[:documents]
        # First spread one fragment per selected document, then alternate longest and
        # shortest remaining fragments. Large JSON stays represented without dominating.
        choices = {}
        for item in selected:
            sorted_lengths = sorted(item["lengths"], key=lambda pair: (-pair[1], pair[0]))
            ordered = []
            while sorted_lengths:
                ordered.append(sorted_lengths.pop(0)[0])
                if sorted_lengths: ordered.append(sorted_lengths.pop()[0])
            choices[item["source_id"]] = ordered
        output = []
        turn = 0
        while len(output) < limit:
            added = False
            for item in selected:
                ordinals = choices[item["source_id"]]
                if turn >= len(ordinals): continue
                ordinal = ordinals[turn]
                if source_kind == "semantic-complete":
                    text = connection.execute("SELECT text FROM semantic_chunks WHERE path=? AND ordinal=?", (item["_path"], ordinal)).fetchone()[0]
                else:
                    # SQLite substr is 1-based, with Unicode codepoints as in Python.
                    text = connection.execute("SELECT substr(body,?,3000) FROM files WHERE path=?", (ordinal*2650+1, item["_path"])).fetchone()[0]
                prepared = "title: " + item["title"] + " | text: " + text
                output.append({"source_id": item["source_id"], "title": item["title"], "type": item["type"], "extension": item["extension"], "stratum": item["stratum"], "source_bytes": item["source_bytes"], "document_text_characters": item["text_characters"], "ordinal": ordinal, "text": text, "text_characters": len(text), "input": prepared, "input_sha256": digest(prepared), "source_signature_sha256": item["signature_sha256"], "source_profile": item["profile"]})
                added = True
                if len(output) == limit: break
            if not added: break
            turn += 1
        if not allow_small and (len(output) < 48 or len({row["source_id"] for row in output}) < 24):
            raise ValueError("Insufficient extracted coverage: need >=48 fragments and >=24 documents; --allow-small is for fixtures only")
        body = {"schema_version": 1, "purpose": "real extracted-text throughput sample; no human qrels or relevance claim", "source_kind": source_kind, "seed": seed, "candidate_limit": candidate_limit, "candidate_documents": len(candidates), "source_database_name": path.name, "input_format": "title: {title} | text: {text}", "sampling": "bounded path candidate window; round-robin type/source-size/text-length strata; opaque seeded path hashes; longest/shortest chunk alternation", "fragments": output}
        encoded = json.dumps(body, sort_keys=True, separators=(",", ":"), ensure_ascii=False, allow_nan=False)
        return {**body, "corpus_sha256": digest(encoded)}
    finally:
        connection.rollback()
        connection.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--database", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--limit", type=int, default=96)
    parser.add_argument("--documents", type=int, default=48)
    parser.add_argument("--candidate-limit", type=int, default=5000)
    parser.add_argument("--seed", default="scout-real-v1")
    parser.add_argument("--seconds", type=int, default=15)
    parser.add_argument("--allow-small", action="store_true")
    args = parser.parse_args()
    result = sample(args.database, args.limit, args.documents, args.candidate_limit, args.seed, args.allow_small, args.seconds)
    with args.out.open("x", encoding="utf-8") as output:
        json.dump(result, output, ensure_ascii=False, indent=2, allow_nan=False)
    print(json.dumps({"corpus_sha256": result["corpus_sha256"], "fragments": len(result["fragments"]), "documents": len({row["source_id"] for row in result["fragments"]}), "types": sorted({row["type"] for row in result["fragments"]})}))


if __name__ == "__main__": main()
