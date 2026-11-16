"""Capability-policy tests; these do not claim a real GPU benchmark."""
import importlib.util
import os
from pathlib import Path
from types import SimpleNamespace
import unittest
from contextlib import nullcontext
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("worker", Path(__file__).parents[1] / "semantic" / "embedding_worker.py")
worker = importlib.util.module_from_spec(spec)
spec.loader.exec_module(worker)

class DeviceSelection(unittest.TestCase):
    def tearDown(self):
        os.environ.pop("SCOUT_DEVICE", None)
        worker._device = None

    def select(self, requested, available):
        worker._device = None
        os.environ["SCOUT_DEVICE"] = requested
        return worker.select_device(SimpleNamespace(cuda=SimpleNamespace(is_available=lambda: available)))

    def test_auto_uses_gpu_when_available(self):
        self.assertEqual(self.select("auto", True), "cuda")

    def test_auto_keeps_cpu_when_cuda_missing(self):
        self.assertEqual(self.select("auto", False), "cpu")

    def test_explicit_cpu_is_respected(self):
        self.assertEqual(self.select("cpu", True), "cpu")

    def test_explicit_cuda_cannot_claim_cpu_as_gpu(self):
        with self.assertRaisesRegex(RuntimeError, "CUDA no disponible"):
            self.select("cuda", False)

    def test_explicit_cuda_uses_available_gpu(self):
        self.assertEqual(self.select("cuda", True), "cuda")

    def test_unknown_backend_rejected(self):
        with self.assertRaises(ValueError):
            self.select("imaginary", True)

    def test_auto_retries_failed_gpu_batch_on_cpu_with_same_profile(self):
        os.environ["SCOUT_DEVICE"] = "auto"
        worker._device = "cuda"
        class FakeModel:
            device = "cuda"
            def to(self, device):
                self.device = device
            def encode(self, *args, **kwargs):
                if self.device == "cuda":
                    raise RuntimeError("synthetic CUDA OOM")
                return SimpleNamespace(tolist=lambda: [[1.0] + [0.0] * (worker.LOCK["dimension"]-1)])
        with patch.object(worker, "load_model", return_value=FakeModel()), patch.object(worker, "info", side_effect=lambda: {"profile":worker.PROFILE,"device":worker._device}), patch.dict("sys.modules", {"torch":SimpleNamespace(cuda=SimpleNamespace(empty_cache=lambda:None),inference_mode=nullcontext)}):
            result = worker.dispatch({"op":"embed", "texts":["sample"]})
        self.assertEqual(result["device"], "cpu")
        self.assertEqual(result["profile"], worker.PROFILE)
        self.assertEqual(len(result["vectors"][0]), worker.LOCK["dimension"])

    def test_gpu_uses_microbatch_and_cpu_keeps_bounded_batch(self):
        for device, expected in (("cuda", 1), ("cpu", 4)):
            with self.subTest(device=device):
                worker._device = device
                captured = {}
                def encode(*args, **kwargs):
                    captured.update(kwargs)
                    return SimpleNamespace(tolist=lambda: [[1.] * worker.LOCK["dimension"]] * 4)
                with patch.object(worker, "load_model", return_value=SimpleNamespace(encode=encode)), patch.object(worker, "info", return_value={"device":device}), patch.dict("sys.modules", {"torch":SimpleNamespace(inference_mode=nullcontext)}):
                    result=worker.dispatch({"op":"embed", "texts":["a", "b", "c", "d"]})
                self.assertEqual(captured["batch_size"], expected)
                self.assertEqual(len(result["vectors"]), 4)

    def test_forced_cuda_reports_failure_without_claiming_acceleration(self):
        os.environ["SCOUT_DEVICE"] = "cuda"
        worker._device = "cuda"
        model = SimpleNamespace(encode=lambda *a, **kw: (_ for _ in ()).throw(RuntimeError("synthetic CUDA failure")))
        with patch.object(worker, "load_model", return_value=model), patch.dict("sys.modules", {"torch":SimpleNamespace(inference_mode=nullcontext)}):
            with self.assertRaisesRegex(RuntimeError, "synthetic CUDA failure"):
                worker.dispatch({"op":"embed", "texts":["sample"]})

if __name__ == "__main__":
    unittest.main()
