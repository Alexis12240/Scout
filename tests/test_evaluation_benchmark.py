"""Synthetic evaluator checks, not a benchmark of Scout or any embedding model."""
import copy
import json
import math
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from tools.evaluation.benchmark import (ValidationError, build_manifest, canonical_sha256,
                                        evaluate, percentile, validate_manifest)


class EvaluationTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.contract = {"document_prefix": "title: ", "query_prefix": "query: ", "chunker": {"name": "synthetic", "version": "1", "size": 3000, "overlap": 350, "unit": "characters"}}
        docs = []
        for doc in ("a", "b", "c"):
            (self.root / (doc + ".txt")).write_text("Synthetic " + doc, encoding="utf-8")
            docs.append({"id": doc, "source_path": doc + ".txt", "chunks": [{"ordinal": i, "input": f"title: {doc} | text: synthetic fragment {i}"} for i in range(2)]})
        self.spec = {"schema_version": 1, "name": "evaluator-unit-fixture", "evidence_kind": "synthetic", "input_contract": self.contract, "documents": docs, "queries": [
            {"id": "q1", "input": "query: two relevant files", "split": "evaluation", "category": "meaning", "answerable": True, "qrels": [{"document_id": "a", "relevance": 3, "chunk_ordinals": [1]}, {"document_id": "b", "relevance": 1}]},
            {"id": "none", "input": "query: no relevant result", "split": "evaluation", "category": "no-answer", "answerable": False, "qrels": []},
            {"id": "tune", "input": "query: tuning query", "split": "tune", "category": "name", "answerable": True, "qrels": [{"document_id": "c", "relevance": 1}]}]}
        self.manifest = build_manifest(self.spec, self.root)
        profile = {"model_id": "synthetic-no-model", "model_revision": "fixture-v1", "artifact_sha256": "0" * 64, "runtime": "no-runtime", "runtime_version": "fixture", "backend": "none", "precision": "synthetic", "dimensions": 256, "pooling": "fixture", "normalization": "l2", "tokenizer_revision": "fixture", "max_tokens": 1024, "truncation": "fixture", "input_contract": self.contract}
        self.run = {"schema_version": 1, "manifest_sha256": self.manifest["manifest_sha256"], "profile": profile, "profile_sha256": canonical_sha256(profile), "measurement": {"clock": "monotonic", "latency_scope": "fabricated fixture values for evaluator tests only", "cold_policy": "synthetic labels, no cold model was measured", "environment": {"synthetic": True}}, "samples": []}
        for phase in ("cold", "warm"):
            for rep in range(3):
                for query in self.manifest["queries"]:
                    hits = []
                    if query["id"] == "q1":
                        hits = [self.hit("a", 1, .9), self.hit("a", 0, .8), self.hit("c", 0, .7), self.hit("b", 0, .6)]
                    elif query["id"] == "tune":
                        hits = [self.hit("c", 0, .9)]
                    self.run["samples"].append({"query_id": query["id"], "phase": phase, "repetition": rep, "elapsed_ms": (100 if phase == "cold" else 10) + rep * 10, "stage_ms": {"search": 1 + rep}, "results": hits})

    @staticmethod
    def hit(doc, ordinal, score):
        return {"document_id": doc, "chunk_ordinal": ordinal, "score": score}

    def test_file_level_metrics_collapse_chunk_duplicates(self):
        report = evaluate(self.manifest, self.run, (1, 2, 3))
        row = report["per_query"][0]
        self.assertEqual(row["ranking_by_file"], ["a", "c", "b"])
        self.assertEqual(row["metrics"]["recall@1"], .5)
        self.assertEqual(row["metrics"]["recall@2"], .5)
        self.assertEqual(row["metrics"]["recall@3"], 1)
        self.assertEqual(row["metrics"]["mrr"], 1)
        expected = (7 + 1 / math.log2(4)) / (7 + 1 / math.log2(3))
        self.assertAlmostEqual(row["metrics"]["ndcg@3"], expected)
        self.assertIn("Synthetic fixture", report["quality_claim"])

    def test_cold_warm_quantiles_and_stage_counts(self):
        report = evaluate(self.manifest, self.run)
        timing = {(r["phase"], r["query_id"]): r for r in report["timing_by_query"]}
        self.assertEqual(timing["cold", "q1"]["timing"]["p50_ms"], 110)
        self.assertEqual(timing["warm", "q1"]["timing"]["p95_ms"], 29)
        self.assertEqual(timing["warm", "q1"]["stages"]["search"]["samples"], 3)
        self.assertEqual(percentile([8], 95), 8)

    def test_late_first_relevant_and_empty_answerable_rankings(self):
        self.run["samples"][0]["results"] = [self.hit("c", 0, .9), self.hit("b", 1, .8), self.hit("a", 0, .7)]
        row = evaluate(self.manifest, self.run, (1, 3))["per_query"][0]
        self.assertEqual(row["metrics"]["mrr"], .5)
        self.assertEqual(row["metrics"]["recall@1"], 0)
        self.assertEqual(row["metrics"]["ndcg@1"], 0)
        self.run["samples"][0]["results"] = []
        row = evaluate(self.manifest, self.run, (1,))["per_query"][0]
        self.assertEqual(row["metrics"], {"recall@1": 0, "ndcg@1": 0, "mrr": 0})

    def test_no_answer_and_tuning_not_mixed_with_evaluation(self):
        report = evaluate(self.manifest, self.run, (1,))
        result = next(r for r in report["summaries"] if r["phase"] == "warm" and r["split"] == "evaluation")
        self.assertEqual(result["query_count"], 2)
        self.assertEqual(result["answerable_query_count"], 1)
        self.assertEqual(result["metrics"]["recall@1"], .5)
        self.assertEqual(result["no_answer_nonempty_rate"], 0)
        for sample in self.run["samples"]:
            if sample["query_id"] == "none":
                sample["results"] = [self.hit("a", 0, .2)]
        report = evaluate(self.manifest, self.run)
        self.assertTrue(next(r for r in report["per_query"] if r["query_id"] == "none")["no_answer_nonempty"])

    def test_missing_query_coverage_rejected(self):
        self.run["samples"].pop()
        with self.assertRaisesRegex(ValidationError, "coverage"):
            evaluate(self.manifest, self.run)

    def test_duplicate_sample_rejected(self):
        self.run["samples"].append(copy.deepcopy(self.run["samples"][0]))
        with self.assertRaisesRegex(ValidationError, "Duplicate query"):
            evaluate(self.manifest, self.run)

    def test_nonfinite_negative_and_unsorted_results_rejected(self):
        for mutation in (lambda r: r["samples"][0].update(elapsed_ms=-1), lambda r: r["samples"][0].update(elapsed_ms=float("nan")), lambda r: r["samples"][0]["results"][0].update(score=float("inf")), lambda r: r["samples"][0]["results"][1].update(score=5)):
            run = copy.deepcopy(self.run)
            mutation(run)
            with self.assertRaises(ValidationError):
                evaluate(self.manifest, run)

    def test_duplicate_and_out_of_range_chunks_rejected(self):
        for hit in (self.hit("a", 1, .8), self.hit("a", 5, .8), self.hit("unknown", 0, .8)):
            run = copy.deepcopy(self.run)
            run["samples"][0]["results"][1] = hit
            with self.assertRaises(ValidationError):
                evaluate(self.manifest, run)

    def test_profile_digest_and_input_contract_changes_rejected(self):
        self.run["profile"]["precision"] = "q8"
        with self.assertRaisesRegex(ValidationError, "profile hash"):
            evaluate(self.manifest, self.run)
        self.run["profile_sha256"] = canonical_sha256(self.run["profile"])
        evaluate(self.manifest, self.run)  # A distinct complete profile is allowed, never vector mixing.
        self.run["profile"]["input_contract"] = {**self.contract, "query_prefix": "different: "}
        self.run["profile_sha256"] = canonical_sha256(self.run["profile"])
        with self.assertRaisesRegex(ValidationError, "contract"):
            evaluate(self.manifest, self.run)

    def test_input_and_corpus_tampering_rejected(self):
        self.manifest["documents"][0]["chunks"][0]["input"] += "changed"
        with self.assertRaisesRegex(ValidationError, "manifest hash"):
            validate_manifest(self.manifest)
        body = {k: v for k, v in self.manifest.items() if k != "manifest_sha256"}
        self.manifest["manifest_sha256"] = canonical_sha256(body)
        with self.assertRaisesRegex(ValidationError, "input hash"):
            validate_manifest(self.manifest)

    def test_original_file_changes_detected(self):
        validate_manifest(self.manifest, self.root)
        (self.root / "a.txt").write_text("changed", encoding="utf-8")
        with self.assertRaisesRegex(ValidationError, "Source file changed"):
            validate_manifest(self.manifest, self.root)

    def test_reproducible_manifest_and_source_escape_rejected(self):
        self.assertEqual(self.manifest, build_manifest(self.spec, self.root))
        for path in ("../outside.txt", "C:/Windows/win.ini", "/outside.txt"):
            spec = copy.deepcopy(self.spec)
            spec["documents"][0]["source_path"] = path
            with self.assertRaises(ValidationError):
                build_manifest(spec, self.root)

    def test_invalid_qrels_prefix_and_ordinals_rejected(self):
        for mutation in (lambda s: s["queries"][0]["qrels"][0].update(document_id="missing"), lambda s: s["queries"][0]["qrels"][0].update(chunk_ordinals=[99]), lambda s: s["documents"][0]["chunks"][0].update(input="missing prefix"), lambda s: s["documents"][0]["chunks"][1].update(ordinal=0)):
            spec = copy.deepcopy(self.spec)
            mutation(spec)
            with self.assertRaises(ValidationError):
                build_manifest(spec, self.root)

    def test_cli_round_trip_without_model_or_source_modification(self):
        script = Path(__file__).resolve().parents[1] / "tools/evaluation/benchmark.py"
        spec, manifest, run, report = [self.root / name for name in ("spec.json", "manifest.json", "run.json", "report.json")]
        spec.write_text(json.dumps(self.spec), encoding="utf-8")
        run.write_text(json.dumps(self.run), encoding="utf-8")
        subprocess.run([sys.executable, str(script), "manifest", "--spec", str(spec), "--root", str(self.root), "--out", str(manifest)], check=True, capture_output=True)
        subprocess.run([sys.executable, str(script), "report", "--manifest", str(manifest), "--run", str(run), "--verify-root", str(self.root), "--k", "1", "3", "--out", str(report)], check=True, capture_output=True)
        result = json.loads(report.read_text(encoding="utf-8"))
        self.assertEqual(result["evidence_kind"], "synthetic")
        self.assertEqual((self.root / "a.txt").read_text(encoding="utf-8"), "Synthetic a")


if __name__ == "__main__":
    unittest.main()
