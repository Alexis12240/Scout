"""Check installed dependencies without loading or downloading any model."""
import importlib
import sys
import importlib.metadata
from pathlib import Path


def main():
    try:
        if "--exact" in sys.argv:
            requirements = Path(__file__).with_name("requirements.txt").read_text().splitlines()
            requirements += ["torch==2.14.1", "torchvision==0.29.1"]
            for requirement in requirements:
                name, version = requirement.split("==")
                name = name.split("[")[0]
                actual = importlib.metadata.version(name).split("+")[0]
                if actual != version:
                    raise RuntimeError(f"{name}: se requiere {version}; instalado {actual}")
            import torch
            expected = "CUDA" if "--cuda" in sys.argv else "CPU"
            if (torch.version.cuda is not None) != (expected == "CUDA"):
                raise RuntimeError(f"Se requiere PyTorch {expected}")
        for name in ("torch", "torchvision", "sentence_transformers", "transformers", "PIL"):
            module = importlib.import_module(name)
            print(f"OK {name}: {getattr(module, '__version__', 'importado')}", flush=True)
        from transformers.models.embedding_gemma2.processing_embedding_gemma2 import EmbeddingGemma2Processor
        print("OK procesador EmbeddingGemma 2", flush=True)
    except Exception as exc:
        print(f"ERROR de dependencias: {type(exc).__name__}: {exc}", file=sys.stderr, flush=True)
        return 1
    print("Dependencias listas. Esta comprobacion no descarga ni carga pesos del modelo.", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
