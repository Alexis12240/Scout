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
        os.environ.pop("SCOUT_PERFORMANCE", None)
        os.environ.pop("SCOUT_ON_BATTERY", None)
        worker._device = None
        worker._cuda_batch_limit = 4
        worker._calibrated = False
        worker._tuning = "Sin calibración"

    def select(self, requested, available):
        worker._device = None
        os.environ["SCOUT_DEVICE"] = requested
        return worker.select_device(SimpleNamespace(cuda=SimpleNamespace(is_available=lambda: available)))

    def test_auto_uses_gpu_when_available(self):
        self.assertEqual(self.select("auto", True), "cuda")

    def test_auto_keeps_cpu_when_cuda_missing(self):
        self.assertEqual(self.select("auto", False), "cpu")

    def test_auto_on_battery_avoids_cuda_probe_and_keeps_profile(self):
        os.environ["SCOUT_ON_BATTERY"]="1"
        original=worker.PROFILE
        def forbidden():
            raise AssertionError("No despertar NVIDIA en batería")
        os.environ["SCOUT_DEVICE"]="auto"
        self.assertEqual(worker.select_device(SimpleNamespace(cuda=SimpleNamespace(is_available=forbidden))),"cpu")
        self.assertEqual(worker.PROFILE,original)
        self.assertIn("batería",worker._device_note)

    def test_manual_cuda_overrides_battery_saving(self):
        os.environ["SCOUT_ON_BATTERY"]="1"
        self.assertEqual(self.select("cuda", True), "cuda")

    def test_explicit_cpu_does_not_probe_cuda(self):
        os.environ["SCOUT_DEVICE"]="cpu"
        def forbidden():
            raise AssertionError("CPU no necesita despertar NVIDIA")
        self.assertEqual(worker.select_device(SimpleNamespace(cuda=SimpleNamespace(is_available=forbidden))),"cpu")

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

    def test_gpu_and_cpu_use_bounded_parallel_batches(self):
        for device, expected in (("cuda", 4), ("cpu", 4)):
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

    def test_cuda_oom_halves_batch_before_any_cpu_fallback(self):
        worker._device = "cuda"
        attempts = []
        def encode(texts, **kwargs):
            attempts.append(kwargs["batch_size"])
            if kwargs["batch_size"] > 1:
                raise RuntimeError("CUDA out of memory")
            return SimpleNamespace(tolist=lambda: [[1.] * worker.LOCK["dimension"]] * len(texts))
        with patch.object(worker, "load_model", return_value=SimpleNamespace(encode=encode)), patch.object(worker, "info", return_value={"device":"cuda"}), patch.dict("sys.modules", {"torch":SimpleNamespace(cuda=SimpleNamespace(empty_cache=lambda:None),inference_mode=nullcontext)}):
            result=worker.dispatch({"op":"embed", "texts":["a", "b", "c", "d"]})
        self.assertEqual(attempts, [4, 2, 1])
        self.assertEqual(result["device"], "cuda")
        self.assertEqual(result["batch_size"], 1)
        self.assertGreaterEqual(result["encode_ms"], 0)
        self.assertEqual(worker._cuda_batch_limit, 1)

    def test_protocol_accepts_eight_and_rejects_nine_fragments(self):
        worker._device = "cpu"
        def encode(texts, **kwargs):
            return SimpleNamespace(tolist=lambda: [[1.] * worker.LOCK["dimension"]] * len(texts))
        with patch.object(worker, "load_model", return_value=SimpleNamespace(encode=encode)), patch.object(worker, "info", return_value={"device":"cpu"}), patch.dict("sys.modules", {"torch":SimpleNamespace(inference_mode=nullcontext)}):
            result=worker.dispatch({"op":"embed", "texts":["sample"]*8})
            self.assertEqual(len(result["vectors"]), 8)
            self.assertEqual(result["batch_size"], 4)
            with self.assertRaises(ValueError):
                worker.dispatch({"op":"embed", "texts":["sample"]*9})

    def test_forced_cuda_reports_failure_without_claiming_acceleration(self):
        os.environ["SCOUT_DEVICE"] = "cuda"
        worker._device = "cuda"
        model = SimpleNamespace(encode=lambda *a, **kw: (_ for _ in ()).throw(RuntimeError("synthetic CUDA failure")))
        with patch.object(worker, "load_model", return_value=model), patch.dict("sys.modules", {"torch":SimpleNamespace(inference_mode=nullcontext)}):
            with self.assertRaisesRegex(RuntimeError, "synthetic CUDA failure"):
                worker.dispatch({"op":"embed", "texts":["sample"]})

    def test_maximum_compares_same_texts_and_retains_faster_batch(self):
        os.environ["SCOUT_PERFORMANCE"]="maximum"
        worker._device="cuda"
        calls=[]
        def encode(texts, **kwargs):
            calls.append((tuple(texts),kwargs["batch_size"]))
            return SimpleNamespace(tolist=lambda:[[1.]*worker.LOCK["dimension"]]*len(texts))
        torch=SimpleNamespace(inference_mode=nullcontext,cuda=SimpleNamespace(synchronize=lambda:None))
        texts=[str(i) for i in range(8)]
        with patch.dict("sys.modules",{"torch":torch}), patch.object(worker.time,"perf_counter",side_effect=[0,5,6,10,11,14,15,17]):
            result=worker.calibrate_maximum(SimpleNamespace(encode=encode),texts)
        self.assertEqual(calls,[(tuple(texts[:1]),1),(tuple(texts),1),(tuple(texts),2),(tuple(texts),4),(tuple(texts),8)])
        self.assertEqual(result[1],8)
        self.assertEqual(worker._cuda_batch_limit,8)
        self.assertEqual(worker.PROFILE, f"{worker.LOCK['model']}@{worker.LOCK['revision']}|text-f32|{worker.LOCK['dimension']}|3000-350|v1")
        self.assertIsNone(worker.calibrate_maximum(None,texts))

    def test_maximum_can_keep_four_when_eight_is_slower(self):
        os.environ["SCOUT_PERFORMANCE"]="maximum";worker._device="cuda"
        model=SimpleNamespace(encode=lambda texts,**kw:SimpleNamespace(tolist=lambda:[[1.]*256]*len(texts)))
        torch=SimpleNamespace(inference_mode=nullcontext,cuda=SimpleNamespace(synchronize=lambda:None))
        with patch.dict("sys.modules",{"torch":torch}),patch.object(worker.time,"perf_counter",side_effect=[0,6,7,11,12,14,15,19]):
            result=worker.calibrate_maximum(model,["sample"]*8)
        self.assertEqual(result[1],4)
        self.assertEqual(worker._cuda_batch_limit,4)

    def test_maximum_stops_growing_after_memory_pressure(self):
        os.environ["SCOUT_PERFORMANCE"]="maximum";worker._device="cuda";attempts=[]
        def encode(texts,**kw):
            attempts.append(kw["batch_size"])
            if kw["batch_size"]>2:raise RuntimeError("CUDA out of memory")
            return SimpleNamespace(tolist=lambda:[[1.]*256]*len(texts))
        torch=SimpleNamespace(inference_mode=nullcontext,cuda=SimpleNamespace(synchronize=lambda:None,empty_cache=lambda:None))
        with patch.dict("sys.modules",{"torch":torch}),patch.object(worker.time,"perf_counter",side_effect=[0,5,6,9,10,14]):
            result=worker.calibrate_maximum(SimpleNamespace(encode=encode),["sample"]*8)
        self.assertEqual(attempts,[1,1,2,4,2])
        self.assertEqual(result[1],2)
        self.assertEqual(worker._cuda_batch_limit,2)

    def test_maximum_skips_cpu_small_requests_and_standard_mode(self):
        os.environ["SCOUT_PERFORMANCE"]="maximum"
        worker._device="cpu";self.assertIsNone(worker.calibrate_maximum(None,["a"]*8))
        worker._device="cuda";self.assertIsNone(worker.calibrate_maximum(None,["a"]*4))
        os.environ["SCOUT_PERFORMANCE"]="standard"
        self.assertIsNone(worker.calibrate_maximum(None,["a"]*8))

    def test_maximum_can_select_one_without_changing_precision_or_inputs(self):
        os.environ["SCOUT_PERFORMANCE"]="maximum";worker._device="cuda"
        calls=[]
        def encode(texts,**kwargs):
            calls.append((tuple(texts),kwargs["batch_size"]))
            return SimpleNamespace(tolist=lambda:[[1.]*256]*len(texts))
        torch=SimpleNamespace(inference_mode=nullcontext,cuda=SimpleNamespace(synchronize=lambda:None))
        texts=["mixed-length-"+str(i) for i in range(8)]
        original=worker.PROFILE
        with patch.dict("sys.modules",{"torch":torch}),patch.object(worker.time,"perf_counter",side_effect=[0,2,3,6,7,11,12,17]):
            result=worker.calibrate_maximum(SimpleNamespace(encode=encode),texts)
        self.assertEqual(result[1],1)
        self.assertEqual(worker.PROFILE,original)
        self.assertEqual([entry[0] for entry in calls[1:]],[tuple(texts)]*4)

if __name__ == "__main__":
    unittest.main()
