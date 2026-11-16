"""Check installed dependencies without loading or downloading any model."""
import importlib
import sys


def main():
    try:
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
