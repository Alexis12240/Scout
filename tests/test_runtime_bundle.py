"""Offline distribution tests. Synthetic artifacts are never executed or called real runtimes."""
import copy
import hashlib
import importlib.util
import io
import json
from pathlib import Path
import shutil
import tarfile
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("scout_runtime", ROOT / "tools/Prepare-Core01Runtime.py")
runtime = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runtime)


class RuntimeBundleChecks(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix="ScoutRuntimeChecks-")
        self.root = Path(self.temporary.name)
        self.inputs = self.root / "inputs"
        self.inputs.mkdir()
        self.lock = copy.deepcopy(json.loads(runtime.LOCK.read_text()))
        for key, asset in self.lock["Assets"].items():
            path = self.inputs / asset["File"]
            if key in ("llama", "poppler", "whisper"):
                files = {
                    "llama": {"llama-server.exe": b"never executed", "llama.dll": b"native fixture", "LICENSE": b"license fixture"},
                    "poppler": {"poppler/Library/bin/pdftoppm.exe": b"raster fixture", "poppler/Library/bin/pdfinfo.exe": b"info fixture",
                                "poppler/Library/bin/poppler.dll": b"pdf fixture", "poppler/share/fonts/font.dat": b"font fixture", "poppler/LICENSE": b"license fixture"},
                    "whisper": {"bin/whisper-cli.exe": b"never executed", "bin/whisper.dll": b"speech fixture", "LICENSE": b"license fixture"}
                }[key]
                with zipfile.ZipFile(path, "w") as archive:
                    for name, data in files.items():
                        archive.writestr(name, data)
            elif key == "pdfium":
                with tarfile.open(path, "w:gz") as pkg:
                    data = b"pdfium fixture"
                    info = tarfile.TarInfo("bin/pdfium.dll")
                    info.size = len(data)
                    pkg.addfile(info, io.BytesIO(data))
            else:
                path.write_bytes(b"synthetic " + key.encode())
            asset["Sha256"] = runtime.digest(path)

    def tearDown(self):
        self.temporary.cleanup()

    def prepare(self, media=True, speech=True):
        target = self.root / "app/runtime"
        runtime.prepare(self.inputs, target, media, speech, lock=self.lock)
        return target

    def test_complete_bundle_relocates_and_retains_data_and_licenses(self):
        target = self.prepare()
        count = runtime.verify(target)
        self.assertGreater(count, 10)
        moved = self.root / "relocated/runtime"
        moved.parent.mkdir()
        shutil.move(target, moved)
        self.assertEqual(runtime.verify(moved), count)
        self.assertEqual((moved / "pdf/poppler/share/fonts/font.dat").read_bytes(), b"font fixture")
        self.assertTrue((moved / "speech/LICENSE").exists())
        for name in ["scout-runtime.json", "media-tools.json", "speech-tools.json", "runtime-inventory.json"]:
            text = (moved / name).read_text()
            self.assertNotIn(str(self.root), text)
            self.assertNotIn("C:\\\\Work", text)
        media = json.loads((moved / "media-tools.json").read_text())
        self.assertEqual(media["Ffmpeg"]["Sha256"], self.lock["Assets"]["ffmpeg"]["Sha256"].upper())
        self.assertTrue(runtime.relative_path(moved, media["Pdf"]["Rasterizer"]["Path"]).exists())

    def test_native_only_is_explicit_and_contains_no_fake_media_manifest(self):
        target = self.prepare(media=False, speech=False)
        self.assertFalse((target / "media-tools.json").exists())
        self.assertFalse((target / "speech-tools.json").exists())
        self.assertEqual(set(json.loads((target / "runtime-inventory.json").read_text())["Sources"]), {"llama", "model", "projector"})

    def test_bad_input_cannot_publish_or_modify_existing_files(self):
        asset = self.lock["Assets"]["model"]
        (self.inputs / asset["File"]).write_bytes(b"wrong bytes")
        target = self.root / "app/runtime"
        with self.assertRaisesRegex(ValueError, "incompatible pinned input"):
            runtime.prepare(self.inputs, target, True, True, lock=self.lock)
        self.assertFalse(target.exists())
        self.assertFalse(list(self.root.rglob(".scout-runtime-*")))

    def test_destination_is_never_replaced(self):
        target = self.prepare()
        before = {str(p.relative_to(target)): runtime.digest(p) for p in target.rglob("*") if p.is_file()}
        with self.assertRaisesRegex(ValueError, "already exists"):
            runtime.prepare(self.inputs, target, lock=self.lock)
        self.assertEqual(before, {str(p.relative_to(target)): runtime.digest(p) for p in target.rglob("*") if p.is_file()})

    def test_inventory_detects_tampering_missing_and_extra_files(self):
        target = self.prepare()
        file = target / self.lock["Assets"]["model"]["File"]
        original = file.read_bytes()
        file.write_bytes(original + b"tampered")
        with self.assertRaisesRegex(ValueError, "missing or changed"):
            runtime.verify(target)
        file.unlink()
        with self.assertRaisesRegex(ValueError, "missing or changed"):
            runtime.verify(target)
        file.write_bytes(original)
        (target / "unlisted.dll").write_bytes(b"not in package")
        with self.assertRaisesRegex(ValueError, "unlisted"):
            runtime.verify(target)

    def test_archive_paths_and_case_collisions_fail_before_publication(self):
        for names in [("../outside",), ("C:/outside",), ("dir\\outside",), ("a.dll", "A.dll")]:
            with self.subTest(names=names):
                asset = self.lock["Assets"]["llama"]
                archive_path = self.inputs / asset["File"]
                with zipfile.ZipFile(archive_path, "w") as archive:
                    for name in names:
                        archive.writestr(name, "unsafe fixture")
                asset["Sha256"] = runtime.digest(archive_path)
                target = self.root / "app/runtime"
                with self.assertRaises(ValueError):
                    runtime.prepare(self.inputs, target, lock=self.lock)
                self.assertFalse(target.exists())
                self.assertFalse(list(self.root.rglob(".scout-runtime-*")))
                self.assertFalse((self.root / "outside").exists())

    def test_archive_links_are_rejected(self):
        path = self.root / "links.zip"
        info = zipfile.ZipInfo("linked")
        info.create_system = 3
        info.external_attr = 0o120777 << 16
        with zipfile.ZipFile(path, "w") as archive:
            archive.writestr(info, "../../outside")
        with self.assertRaisesRegex(ValueError, "linked"):
            runtime.extract(path, self.root / "extracted")

    def test_speech_requires_media(self):
        with self.assertRaisesRegex(ValueError, "Speech requires"):
            self.prepare(media=False, speech=True)

    def test_real_lock_matches_native_and_existing_provisioners(self):
        # Prevent a preparation-only runtime upgrade from changing embedding profiles.
        lock = json.loads(runtime.LOCK.read_text())
        checks = {"llama": "src/Scout.App/Semantica/LlamaPinnedRuntime.cs", "model": "src/Scout.App/Semantica/LlamaRuntimeContracts.cs",
                  "projector": "src/Scout.App/Semantica/LlamaRuntimeContracts.cs", "poppler": "tools/Prepare-Core01Pdf.py",
                  "whisper": "tools/Prepare-Core01Speech.py", "speech_model": "tools/Prepare-Core01Speech.py"}
        for key, source in checks.items():
            self.assertIn(lock["Assets"][key]["Sha256"].lower(), (ROOT / source).read_text(encoding="utf-8-sig").lower())

    def test_preview_semantic_runtime_rejects_missing_semantic_engine_files(self):
        # Regression guard for RC8/RC9 speech-only preview packaging.
        target = self.prepare()
        self.assertTrue(runtime.verify_preview_semantic_runtime(target, lock=self.lock))

        speech_only = self.root / "speech-only/runtime"
        (speech_only / "speech").mkdir(parents=True)
        (speech_only / "speech-models").mkdir(parents=True)
        (speech_only / "speech-tools.json").write_text("{}", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "scout-runtime.json"):
            runtime.verify_preview_semantic_runtime(speech_only, lock=self.lock)

        required_files = [
            "scout-runtime.json",
            "llama-b11671-vulkan/llama-server.exe",
            "llama-b11671-vulkan/llama.dll",
            self.lock["Assets"]["model"]["File"],
            self.lock["Assets"]["projector"]["File"],
        ]
        for rel in required_files:
            with self.subTest(missing=rel):
                copy_dir = self.root / ("missing-" + rel.replace("/", "_").replace(".", "_"))
                shutil.copytree(target, copy_dir)
                (copy_dir / rel).unlink()
                with self.assertRaises(ValueError):
                    runtime.verify_preview_semantic_runtime(copy_dir, lock=self.lock)


if __name__ == "__main__":
    unittest.main()
