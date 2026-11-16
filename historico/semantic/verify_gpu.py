"""Validate the installed CUDA runtime with actual computation, without model weights."""
import torch

if not torch.cuda.is_available():
    raise RuntimeError("CUDA no disponible. Comprueba una GPU NVIDIA compatible y su controlador.")
value = torch.tensor([1.0, 2.0], device="cuda")
assert float((value * value).sum().cpu()) == 5.0
torch.cuda.synchronize()
print(f"OK CUDA: {torch.cuda.get_device_name(0)}; runtime {torch.version.cuda}; calculo real aprobado.", flush=True)
