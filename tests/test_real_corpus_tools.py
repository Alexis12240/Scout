"""Synthetic SQLite/protocol fixtures only; does not read Scout data or load models."""
import copy
import ctypes
import io
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import time
from types import SimpleNamespace
import unittest
from unittest.mock import patch
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
from sample_semantic_corpus import sample
from benchmark_corpus import (ProcessScope, TorchBackend, check_vectors, run_measurements,
                              sha_file, validate_corpus, verify_bundle, environment_snapshot,
                              _SystemPowerStatus, _decode_power_status, native_gpu_layers)


class RealCorpusToolsTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.db = self.root / "semantic.sqlite"
        with sqlite3.connect(self.db) as db:
            self.addCleanup(db.close)
            db.executescript("CREATE TABLE semantic_documents(path TEXT PRIMARY KEY,title TEXT,signature TEXT,profile TEXT);CREATE TABLE semantic_chunks(path TEXT,ordinal INTEGER,text TEXT,vector BLOB,PRIMARY KEY(path,ordinal));")
            for index in range(36):
                extension = ["pdf", "docx", "html", "md", "py", "json"][index % 6]
                path = f"C:\\Synthetic\\doc-{index:02}.{extension}"
                db.execute("INSERT INTO semantic_documents VALUES (?,?,?,?)", (path, f"Título {index}", f"100:{1024*2**(index%12)}:title:root", "fixture-f32"))
                for ordinal, length in enumerate((3000, 70)):
                    db.execute("INSERT INTO semantic_chunks VALUES (?,?,?,?)", (path, ordinal, ("long JSON {} "+str(index)+" ")*200 if ordinal == 0 and extension == "json" else (str(index)+" ")*(length//3), b"not-read"))

    def test_sampling_reproducible_diverse_readonly_exact_inputs(self):
        before = sha_file(self.db)
        first = sample(self.db, limit=48, documents=24)
        second = sample(self.db, limit=48, documents=24)
        self.assertEqual(first, second)
        self.assertEqual(before, sha_file(self.db))
        self.assertEqual(len(first["fragments"]), 48)
        self.assertEqual(len({r["source_id"] for r in first["fragments"]}), 24)
        self.assertEqual({r["type"] for r in first["fragments"]}, {"pdf", "word", "html", "markdown", "code", "json"})
        self.assertTrue(all("_path" not in row and row["input"].endswith(row["text"]) for row in first["fragments"]))
        validate_corpus(first)
        self.assertNotEqual(first["corpus_sha256"], sample(self.db, limit=48, documents=24, seed="alternate")["corpus_sha256"])

    def test_index_fallback_extracts_bounded_character_chunks(self):
        db_path = self.root / "index.sqlite"
        text = "a"*7000
        with sqlite3.connect(db_path) as db:
            self.addCleanup(db.close)
            db.execute("CREATE TABLE files(path TEXT,name TEXT,bytes INTEGER,body TEXT,stamp INTEGER)")
            db.execute("INSERT INTO files VALUES(?,?,?,?,?)", ("C:\\Synthetic\\x.md", "x", 8000, text, 1))
        result = sample(db_path, allow_small=True)
        self.assertEqual(result["source_kind"], "index-extracted-text")
        self.assertEqual(len(result["fragments"]), 3)
        self.assertEqual({r["ordinal"]: r["text"] for r in result["fragments"]}, {0: text[:3000], 1: text[2650:5650], 2: text[5300:]})
        with self.assertRaisesRegex(ValueError, "Insufficient"):
            sample(db_path)

    def test_corpus_tampering_rejected_before_model_start(self):
        corpus = sample(self.db, limit=48, documents=24)
        corpus["fragments"][0]["input"] += "bad"
        with self.assertRaisesRegex(ValueError, "hash"):
            validate_corpus(corpus)

    def test_vectors_reject_invalid_count_dimensions_nonfinite_and_zero(self):
        vector = [1.0]+[0.0]*255
        self.assertEqual(check_vectors([vector], 1)[0], vector)
        for vectors, count in (([], 1), ([[1.0]], 1), ([[0.0]*256], 1), ([[float("nan")]+[0.0]*255], 1)):
            with self.assertRaises(ValueError): check_vectors(vectors, count)

    def test_native_zip_and_extracted_members_are_pinned(self):
        archive = self.root / "bundle.zip"
        server = self.root / "llama-server.exe"
        dll = self.root / "ggml.dll"
        server.write_bytes(b"synthetic server");dll.write_bytes(b"synthetic dll")
        with zipfile.ZipFile(archive, "w") as zipped:
            zipped.write(server, server.name);zipped.write(dll, dll.name)
        verify_bundle(server, archive, sha_file(archive))
        dll.write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "differs"):
            verify_bundle(server, archive, sha_file(archive))

    def test_measurement_plan_same_inputs_three_repetitions_and_actual_tokens(self):
        corpus = sample(self.db, limit=48, documents=24)
        class FakeBackend:
            calls = []
            def embed(self, inputs):
                self.calls.append(list(inputs));return {"reported_prompt_tokens": 5*len(inputs)}
        fake = FakeBackend()
        result = run_measurements(fake, corpus, 3, (1, 8))
        self.assertEqual(len(result["summaries"]), 6)
        self.assertTrue(all(r["inputs"] == 48 and r["reported_tokens_per_second"] > 0 for r in result["summaries"]))
        self.assertEqual(len(fake.calls), 1+3*(48+6))
        self.assertEqual(fake.calls[1], [corpus["fragments"][0]["input"]])
        with self.assertRaises(ValueError): run_measurements(fake, corpus, 2)

    def _worker(self, body):
        worker = self.root / "fixture_worker.py"
        worker.write_text(body, encoding="utf-8")
        worker.with_name("model-lock.json").write_text('{"model":"synthetic","revision":"test","dimension":256}', encoding="utf-8")
        return SimpleNamespace(worker=worker, python=Path(sys.executable), torch_device="cpu", timeout=2)

    def test_piped_worker_protocol_and_shutdown(self):
        args = self._worker("import json,sys\nfor line in sys.stdin:\n r=json.loads(line);print(json.dumps({'event':'fixture'}),flush=True);print(json.dumps({'id':r['id'],'ok':True,'profile':'fixture','device':'cpu','vectors':[[1.0]+[0.0]*255 for t in r['texts']]}),flush=True)\n")
        with (self.root / "worker.log").open("w") as log:
            backend = TorchBackend(args, log)
            process = backend.scope.process
            try:
                result = backend.embed(["title: exact | text: fixture"])
                self.assertEqual(result["profile"], "fixture")
            finally: backend.close()
            self.assertIsNotNone(process.poll())

    def test_worker_timeout_closes_owned_process(self):
        args = self._worker("import time\ntime.sleep(30)\n")
        args.timeout = .1
        with (self.root / "timeout.log").open("w") as log:
            backend = TorchBackend(args, log)
            process = backend.scope.process
            try:
                with self.assertRaises(TimeoutError): backend.embed(["fixture"])
            finally: backend.close()
            self.assertIsNotNone(process.poll())

    def test_worker_utf8_overrides_inherited_cp1252_and_separates_stderr(self):
        args = self._worker("import json,sys\nfor line in sys.stdin:\n r=json.loads(line);print('diagnóstico con acento',file=sys.stderr,flush=True);print(json.dumps({'id':r['id'],'ok':True,'profile':'sintético','device':'cpu','echo':r['texts'][0],'vectors':[[1.0]+[0.0]*255 for t in r['texts']]},ensure_ascii=False),flush=True)\n")
        log_path = self.root / "utf8.log"
        with patch.dict(os.environ, {"PYTHONIOENCODING": "cp1252", "PYTHONUTF8": "0"}):
            with log_path.open("w", encoding="utf-8") as log:
                backend = TorchBackend(args, log)
                try:
                    result = backend.embed(["title: Niño π | text: configuración"])
                    self.assertEqual(result["echo"], "title: Niño π | text: configuración")
                    self.assertEqual(result["profile"], "sintético")
                finally: backend.close()
        self.assertIn("diagnóstico con acento", log_path.read_text(encoding="utf-8"))

    def _unlink_released_log(self, path, timeout=0.5):
        # Process termination and job accounting reach zero before Windows
        # finishes asynchronous kernel/AV handle rundown on the inherited log.
        deadline = time.monotonic() + timeout
        while True:
            try:
                path.unlink()
                return
            except PermissionError as err:
                if getattr(err, "winerror", None) != 32 or time.monotonic() >= deadline:
                    raise
                time.sleep(0.01)

    def test_malformed_worker_stdout_fails_fast_and_closes_process(self):
        for payload, message in (("b'\\xf3\\n'", "UTF-8"), ("b'not-json\\n'", "JSON-object")):
            with self.subTest(message=message):
                args = self._worker(f"import sys,time\nsys.stdout.buffer.write({payload});sys.stdout.buffer.flush();time.sleep(30)\n")
                with (self.root / "malformed.log").open("w") as log:
                    backend = TorchBackend(args, log)
                    process = backend.scope.process
                    try:
                        with self.assertRaisesRegex(RuntimeError, message): backend.embed(["fixture"])
                        self.assertIsNotNone(process.poll())
                    finally: backend.close()
                    self.assertFalse(backend.reader.is_alive())
                    self.assertTrue(process.stdout.closed)
                    if os.name == "nt": self.assertTrue(backend.scope.tree_stopped)
                self._unlink_released_log(self.root / "malformed.log")

    @unittest.skipUnless(os.name == "nt", "Windows Job Object descendant/log lifetime test")
    def test_fast_malformed_launcher_joins_tree_and_releases_inherited_log(self):
        child = "import sys,time;print('child owns inherited stderr',file=sys.stderr,flush=True);time.sleep(30)"
        # A fast launcher creates the stderr-holding descendant immediately. The
        # parent must enter its job before either program is allowed to execute.
        body = f"import subprocess,sys,time\nsubprocess.Popen([sys.executable,'-c',{child!r}])\nsys.stdout.buffer.write(b'\\xf3\\n');sys.stdout.buffer.flush();time.sleep(30)\n"
        args = self._worker(body)
        for iteration in range(20):
            log_path = self.root / f"owned-tree-{iteration}.log"
            with log_path.open("w", encoding="utf-8") as log:
                backend = TorchBackend(args, log)
                process = backend.scope.process
                try:
                    with self.assertRaisesRegex(RuntimeError, "UTF-8"): backend.embed(["fixture"])
                finally: backend.close()
                self.assertIsNotNone(process.poll())
                self.assertTrue(backend.scope.tree_stopped)
                self.assertFalse(backend.reader.is_alive())
                self.assertTrue(process.stdout.closed)
            self._unlink_released_log(log_path)

    def test_power_status_preserves_unknown_values_and_decodes_observations(self):
        unknown = _SystemPowerStatus(255, 255, 255, 0, 0xFFFFFFFF, 0xFFFFFFFF)
        result = _decode_power_status(unknown)
        self.assertIsNone(result["on_ac"])
        self.assertIsNone(result["battery_present"])
        self.assertIsNone(result["battery_percent"])
        self.assertIsNone(result["battery_life_seconds"])
        observed = _decode_power_status(_SystemPowerStatus(1, 8, 73, 1, 200, 400))
        self.assertTrue(observed["on_ac"])
        self.assertTrue(observed["battery_present"])
        self.assertTrue(observed["battery_saver"])
        self.assertEqual(observed["battery_percent"], 73)

    def test_environment_snapshot_records_utc_monotonic_and_interpreter(self):
        with patch("benchmark_corpus._power_snapshot", return_value={"available": False, "reason": "synthetic"}):
            first, second = environment_snapshot(), environment_snapshot()
        self.assertTrue(first["captured_utc"].endswith("+00:00"))
        self.assertGreaterEqual(second["monotonic_ns"], first["monotonic_ns"])
        self.assertTrue(first["python"]["version"])
        self.assertTrue(first["platform"]["system"])
        self.assertFalse(first["power"]["available"])

    def test_explicit_native_cpu_disables_gpu_layers(self):
        self.assertEqual(native_gpu_layers("none"), "0")
        self.assertEqual(native_gpu_layers(" NONE "), "0")
        self.assertEqual(native_gpu_layers("Vulkan1"), "99")
        self.assertEqual(native_gpu_layers("CUDA0"), "99")

    def test_worker_performance_mode_is_explicit_and_reported(self):
        args = self._worker("import json,sys,os\nfor line in sys.stdin:\n r=json.loads(line);print(json.dumps({'id':r['id'],'ok':True,'profile':'same-f32-profile','device':'cpu','performance':os.environ['SCOUT_PERFORMANCE'],'vectors':[[1.0]+[0.0]*255 for t in r['texts']]}),flush=True)\n")
        for mode in ("standard", "maximum"):
            args.performance = mode
            with (self.root / "performance.log").open("w") as log:
                backend = TorchBackend(args, log)
                try:
                    reply = backend.embed(["fixture"])
                    self.assertEqual(reply["performance"], mode)
                    self.assertEqual(backend.profile["performance_requested"], mode)
                    self.assertEqual(reply["profile"], "same-f32-profile")
                finally: backend.close()

    @unittest.skipUnless(os.name == "nt", "Windows Job Object descendant test")
    def test_process_job_kills_descendant(self):
        child = "import subprocess,sys,time;p=subprocess.Popen([sys.executable,'-c','import time;time.sleep(30)']);print(p.pid,flush=True);time.sleep(30)"
        kernel = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel.OpenProcess.restype = ctypes.c_void_p
        kernel.OpenProcess.argtypes = [ctypes.c_ulong, ctypes.c_int, ctypes.c_ulong]
        kernel.WaitForSingleObject.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
        kernel.CloseHandle.argtypes = [ctypes.c_void_p]
        with (self.root / "tree.log").open("w") as log:
            with ProcessScope([sys.executable, "-u", "-c", child], log, pipe=True) as scope:
                child_pid = int(scope.process.stdout.readline())
                handle = kernel.OpenProcess(0x00100000, False, child_pid)
                self.assertTrue(handle)
            try: self.assertEqual(kernel.WaitForSingleObject(handle, 5000), 0)
            finally: kernel.CloseHandle(handle)


if __name__ == "__main__": unittest.main()
