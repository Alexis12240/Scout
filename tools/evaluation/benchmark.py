"""Build explicit corpus manifests and score externally recorded retrieval runs.

Standard library only. This module never starts a model, scans user directories,
extracts documents, downloads anything, or opens Scout databases.
"""
import argparse
import hashlib
import json
import math
from pathlib import Path


class ValidationError(ValueError):
    pass


def canonical_sha256(value):
    data = json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"), allow_nan=False)
    return hashlib.sha256(data.encode("utf-8")).hexdigest()


def _require(condition, message):
    if not condition:
        raise ValidationError(message)


def _object(value, required, optional=()):
    _require(isinstance(value, dict), "Expected an object")
    _require(set(required) <= value.keys(), "Missing fields: " + str(set(required) - value.keys()))
    _require(value.keys() <= set(required) | set(optional), "Unknown fields: " + str(value.keys() - set(required) - set(optional)))


def _text(value, field):
    _require(isinstance(value, str) and bool(value.strip()), f"{field} must be nonempty text")


def _integer(value, minimum, field):
    _require(type(value) is int and value >= minimum, f"{field} must be an integer >= {minimum}")


def _number(value, field, minimum=None):
    _require(type(value) in (int, float) and math.isfinite(value), f"{field} must be finite")
    _require(minimum is None or value >= minimum, f"{field} must be >= {minimum}")


def _digest(value, field):
    _require(isinstance(value, str) and len(value) == 64 and all(c in "0123456789abcdef" for c in value), f"Invalid SHA256: {field}")


def validate_input_contract(contract):
    _object(contract, ("document_prefix", "query_prefix", "chunker"))
    for field in ("document_prefix", "query_prefix"):
        _require(isinstance(contract[field], str), f"{field} must be a string (empty is permitted)")
    chunker = contract["chunker"]
    _object(chunker, ("name", "version", "size", "overlap", "unit"))
    for field in ("name", "version", "unit"):
        _text(chunker[field], field)
    _integer(chunker["size"], 1, "chunk size")
    _integer(chunker["overlap"], 0, "chunk overlap")
    _require(chunker["overlap"] < chunker["size"], "Overlap must be smaller than chunk size")


def validate_profile(profile):
    _object(profile, ("model_id", "model_revision", "artifact_sha256", "runtime", "runtime_version", "backend", "precision", "dimensions", "pooling", "normalization", "tokenizer_revision", "max_tokens", "truncation", "input_contract"))
    for field in ("model_id", "model_revision", "runtime", "runtime_version", "backend", "precision", "pooling", "normalization", "tokenizer_revision", "truncation"):
        _text(profile[field], field)
    _digest(profile["artifact_sha256"], "artifact_sha256")
    _integer(profile["dimensions"], 1, "dimensions")
    _integer(profile["max_tokens"], 1, "max_tokens")
    validate_input_contract(profile["input_contract"])


def _relative_path(relative):
    _text(relative, "source_path")
    portable = Path(relative.replace("\\", "/"))
    _require(not portable.is_absolute() and not portable.root and ":" not in relative and ".." not in portable.parts, "source_path must be relative without parent traversal")
    return portable


def _source_path(root, relative):
    portable = _relative_path(relative)
    root = Path(root).resolve(strict=True)
    resolved = (root / portable).resolve(strict=True)
    _require(resolved.is_relative_to(root) and resolved.is_file(), "Source escapes corpus root or is not a file")
    return resolved


def _file_hash(path):
    digest = hashlib.sha256()
    size = 0
    with path.open("rb") as source:
        for block in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(block)
            size += len(block)
    return digest.hexdigest(), size


def _validate_corpus_body(manifest):
    _require(type(manifest["schema_version"]) is int and manifest["schema_version"] == 1, "Unsupported corpus schema")
    _text(manifest["name"], "corpus name")
    _require(manifest["evidence_kind"] in ("synthetic", "human_annotated", "unreviewed"), "Unknown corpus evidence kind")
    validate_input_contract(manifest["input_contract"])
    _require(isinstance(manifest["documents"], list) and manifest["documents"], "Corpus requires documents")
    documents = {}
    for document in manifest["documents"]:
        _object(document, ("id", "source_path", "source_sha256", "source_bytes", "chunks"))
        _text(document["id"], "document id")
        _require(document["id"] not in documents, "Duplicate document id")
        documents[document["id"]] = document
        _relative_path(document["source_path"])
        _digest(document["source_sha256"], "source_sha256")
        _integer(document["source_bytes"], 0, "source_bytes")
        _require(isinstance(document["chunks"], list) and document["chunks"], "Document requires exact prepared chunks")
        for ordinal, chunk in enumerate(document["chunks"]):
            _object(chunk, ("ordinal", "input", "input_sha256"))
            _require(type(chunk["ordinal"]) is int and chunk["ordinal"] == ordinal, "Chunk ordinals must be contiguous from zero")
            _text(chunk["input"], "exact document input")
            _require(chunk["input"].startswith(manifest["input_contract"]["document_prefix"]), "Document input is missing its declared prefix")
            _require(chunk["input_sha256"] == hashlib.sha256(chunk["input"].encode("utf-8")).hexdigest(), "Document input hash mismatch")
    _require(isinstance(manifest["queries"], list) and manifest["queries"], "Corpus requires queries")
    queries = set()
    for query in manifest["queries"]:
        _object(query, ("id", "input", "input_sha256", "split", "category", "answerable", "qrels"))
        _text(query["id"], "query id")
        _require(query["id"] not in queries, "Duplicate query id")
        queries.add(query["id"])
        _text(query["input"], "exact query input")
        _require(query["input"].startswith(manifest["input_contract"]["query_prefix"]), "Query input is missing its declared prefix")
        _require(query["input_sha256"] == hashlib.sha256(query["input"].encode("utf-8")).hexdigest(), "Query input hash mismatch")
        _require(query["split"] in ("tune", "evaluation"), "Query split must be tune or evaluation")
        _text(query["category"], "query category")
        _require(type(query["answerable"]) is bool and isinstance(query["qrels"], list), "Invalid answerability/qrels")
        _require(query["answerable"] == bool(query["qrels"]), "Answerable queries require positive qrels; no-answer queries require none")
        judged = set()
        for qrel in query["qrels"]:
            _object(qrel, ("document_id", "relevance"), ("chunk_ordinals",))
            document_id = qrel["document_id"]
            _require(document_id in documents and document_id not in judged, "Unknown or duplicate qrel document")
            judged.add(document_id)
            _integer(qrel["relevance"], 1, "graded relevance")
            _require(qrel["relevance"] <= 4, "Relevance must be in 1..4")
            if "chunk_ordinals" in qrel:
                ordinals = qrel["chunk_ordinals"]
                _require(isinstance(ordinals, list) and ordinals and len(set(ordinals)) == len(ordinals), "Invalid expected chunk ordinals")
                _require(all(type(i) is int and 0 <= i < len(documents[document_id]["chunks"]) for i in ordinals), "Expected chunk ordinal out of range")


def build_manifest(spec, root):
    """Hash only explicitly named local files; exact prefixed inputs are supplied by caller."""
    _object(spec, ("schema_version", "name", "evidence_kind", "input_contract", "documents", "queries"))
    body = json.loads(json.dumps(spec, allow_nan=False))
    _require(isinstance(body["documents"], list), "documents must be a list")
    for document in body["documents"]:
        _object(document, ("id", "source_path", "chunks"))
        path = _source_path(root, document["source_path"])
        document["source_sha256"], document["source_bytes"] = _file_hash(path)
        _require(isinstance(document["chunks"], list), "chunks must be a list")
        for chunk in document["chunks"]:
            _object(chunk, ("ordinal", "input"))
            _text(chunk["input"], "exact document input")
            chunk["input_sha256"] = hashlib.sha256(chunk["input"].encode("utf-8")).hexdigest()
    _require(isinstance(body["queries"], list), "queries must be a list")
    for query in body["queries"]:
        _require(isinstance(query, dict) and "input_sha256" not in query, "Input spec query cannot supply a digest")
        _text(query.get("input"), "exact query input")
        query["input_sha256"] = hashlib.sha256(query["input"].encode("utf-8")).hexdigest()
    _validate_corpus_body(body)
    return {**body, "manifest_sha256": canonical_sha256(body)}


def validate_manifest(manifest, root=None):
    _object(manifest, ("schema_version", "name", "evidence_kind", "input_contract", "documents", "queries", "manifest_sha256"))
    body = {key: value for key, value in manifest.items() if key != "manifest_sha256"}
    _require(manifest["manifest_sha256"] == canonical_sha256(body), "Corpus manifest hash mismatch")
    _validate_corpus_body(body)
    if root is not None:
        for document in body["documents"]:
            digest, size = _file_hash(_source_path(root, document["source_path"]))
            _require((digest, size) == (document["source_sha256"], document["source_bytes"]), "Source file changed: " + document["id"])


def percentile(values, percent):
    """Linear interpolation between sorted samples; a singleton retains its value."""
    ordered = sorted(values)
    _require(bool(ordered), "Percentile requires samples")
    position = (len(ordered) - 1) * percent / 100
    lo, hi = math.floor(position), math.ceil(position)
    return ordered[lo] + (ordered[hi] - ordered[lo]) * (position - lo)


def _timing(values):
    return {"samples": len(values), "p50_ms": percentile(values, 50), "p95_ms": percentile(values, 95), "min_ms": min(values), "max_ms": max(values)}


def evaluate(manifest, run, ks=(10,)):
    validate_manifest(manifest)
    _require(ks and all(type(k) is int and k > 0 for k in ks) and len(set(ks)) == len(ks), "Cutoffs must be unique positive integers")
    _object(run, ("schema_version", "manifest_sha256", "profile", "profile_sha256", "measurement", "samples"))
    _require(type(run["schema_version"]) is int and run["schema_version"] == 1 and run["manifest_sha256"] == manifest["manifest_sha256"], "Run corpus/schema mismatch")
    validate_profile(run["profile"])
    _require(run["profile_sha256"] == canonical_sha256(run["profile"]), "Run profile hash mismatch")
    _require(run["profile"]["input_contract"] == manifest["input_contract"], "Run changed prefixes or chunking contract")
    _object(run["measurement"], ("clock", "latency_scope", "cold_policy", "environment"))
    _require(run["measurement"]["clock"] == "monotonic", "Timings require a monotonic clock")
    for field in ("latency_scope", "cold_policy"):
        _text(run["measurement"][field], field)
    _require(isinstance(run["measurement"]["environment"], dict), "Measurement environment must be an object")
    queries = {q["id"]: q for q in manifest["queries"]}
    documents = {d["id"]: d for d in manifest["documents"]}
    _require(isinstance(run["samples"], list) and run["samples"], "Run requires samples")
    rows, seen, groups = [], set(), {}
    for sample in run["samples"]:
        _object(sample, ("query_id", "phase", "repetition", "elapsed_ms", "results"), ("stage_ms",))
        query_id, phase, repetition = sample["query_id"], sample["phase"], sample["repetition"]
        _require(query_id in queries and phase in ("cold", "warm"), "Unknown query or phase")
        _integer(repetition, 0, "repetition")
        key = (query_id, phase, repetition)
        _require(key not in seen, "Duplicate query/phase/repetition")
        seen.add(key)
        groups.setdefault((phase, repetition), set()).add(query_id)
        _number(sample["elapsed_ms"], "elapsed_ms", 0)
        _require(isinstance(sample["results"], list), "results must be a ranked list")
        ranking, chunks, previous = [], set(), math.inf
        for hit in sample["results"]:
            _object(hit, ("document_id", "chunk_ordinal", "score"))
            doc_id, ordinal = hit["document_id"], hit["chunk_ordinal"]
            _require(doc_id in documents, "Unknown result document")
            _integer(ordinal, 0, "result chunk ordinal")
            _require(ordinal < len(documents[doc_id]["chunks"]), "Result chunk ordinal out of range")
            _number(hit["score"], "score")
            _require(hit["score"] <= previous, "Result scores must be descending; preserve the backend tie order")
            previous = hit["score"]
            _require((doc_id, ordinal) not in chunks, "Duplicate result chunk")
            chunks.add((doc_id, ordinal))
            if doc_id not in ranking:
                ranking.append(doc_id)
        query = queries[query_id]
        qrels = {q["document_id"]: q["relevance"] for q in query["qrels"]}
        metrics = {}
        for k in sorted(ks):
            if not qrels:
                metrics[f"recall@{k}"] = metrics[f"ndcg@{k}"] = None
                continue
            metrics[f"recall@{k}"] = sum(d in qrels for d in ranking[:k]) / len(qrels)
            dcg = sum((2 ** qrels.get(d, 0) - 1) / math.log2(i + 2) for i, d in enumerate(ranking[:k]))
            ideal = sum((2 ** grade - 1) / math.log2(i + 2) for i, grade in enumerate(sorted(qrels.values(), reverse=True)[:k]))
            metrics[f"ndcg@{k}"] = dcg / ideal
        metrics["mrr"] = next((1 / (i + 1) for i, d in enumerate(ranking) if d in qrels), 0.0) if qrels else None
        stages = sample.get("stage_ms", {})
        _require(isinstance(stages, dict), "stage_ms must be an object")
        for name, value in stages.items():
            _text(name, "stage name")
            _number(value, "stage_ms", 0)
        rows.append({"query_id": query_id, "split": query["split"], "category": query["category"], "phase": phase, "repetition": repetition, "elapsed_ms": sample["elapsed_ms"], "stage_ms": stages, "ranking_by_file": ranking, "answerable": query["answerable"], "no_answer_nonempty": bool(ranking) if not qrels else None, "metrics": metrics})
    for group, covered in groups.items():
        _require(covered == queries.keys(), "Incomplete query coverage in phase/repetition: " + str(group))
    summaries = []
    for phase in sorted({r["phase"] for r in rows}):
        for split in sorted({r["split"] for r in rows}):
            selected = [r for r in rows if r["phase"] == phase and r["split"] == split]
            if not selected:
                continue
            # Each query gets equal weight regardless of its repetition count.
            metrics = {}
            for metric in selected[0]["metrics"]:
                per_query = []
                for query_id in sorted({r["query_id"] for r in selected}):
                    values = [r["metrics"][metric] for r in selected if r["query_id"] == query_id and r["metrics"][metric] is not None]
                    if values:
                        per_query.append(sum(values) / len(values))
                metrics[metric] = sum(per_query) / len(per_query) if per_query else None
            no_answer = [r for r in selected if not r["answerable"]]
            summaries.append({"phase": phase, "split": split, "query_count": len({r["query_id"] for r in selected}), "answerable_query_count": len({r["query_id"] for r in selected if r["answerable"]}), "metrics": metrics, "timing": _timing([r["elapsed_ms"] for r in selected]), "no_answer_nonempty_rate": sum(r["no_answer_nonempty"] for r in no_answer) / len(no_answer) if no_answer else None})
    timings = []
    for phase, query_id in sorted({(r["phase"], r["query_id"]) for r in rows}):
        selected = [r for r in rows if r["phase"] == phase and r["query_id"] == query_id]
        stage_names = sorted({name for r in selected for name in r["stage_ms"]})
        timings.append({"phase": phase, "query_id": query_id, "timing": _timing([r["elapsed_ms"] for r in selected]), "stages": {name: _timing([r["stage_ms"][name] for r in selected if name in r["stage_ms"]]) for name in stage_names}})
    return {"schema_version": 1, "manifest_sha256": manifest["manifest_sha256"], "evidence_kind": manifest["evidence_kind"], "quality_claim": "Synthetic fixture validates evaluator only; not model quality evidence." if manifest["evidence_kind"] == "synthetic" else "Relevance depends on the supplied annotations; evaluator does not establish their validity.", "profile": run["profile"], "profile_sha256": run["profile_sha256"], "measurement": run["measurement"], "summaries": summaries, "timing_by_query": timings, "per_query": rows}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    build = commands.add_parser("manifest")
    build.add_argument("--spec", required=True, type=Path)
    build.add_argument("--root", required=True, type=Path)
    build.add_argument("--out", required=True, type=Path)
    score = commands.add_parser("report")
    score.add_argument("--manifest", required=True, type=Path)
    score.add_argument("--run", required=True, type=Path)
    score.add_argument("--verify-root", type=Path)
    score.add_argument("--k", type=int, nargs="+", default=[10])
    score.add_argument("--out", required=True, type=Path)
    args = parser.parse_args()
    if args.command == "manifest":
        result = build_manifest(json.loads(args.spec.read_text(encoding="utf-8")), args.root)
    else:
        manifest = json.loads(args.manifest.read_text(encoding="utf-8"))
        validate_manifest(manifest, args.verify_root)
        result = evaluate(manifest, json.loads(args.run.read_text(encoding="utf-8")), args.k)
    args.out.write_text(json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
