"""Inspect installed components; never load weights or access the network."""
import importlib
import importlib.metadata as metadata
import json
import sys
from pathlib import Path


def inspect(backend):
    result = dict(torchReady=False, requirementsReady=False, importsReady=False,
                  backend="missing", torchVersionsReady=False, torchImportsReady=False,
                  requirementsImportsReady=False, problems=[])
    def version(name):
        try:
            return metadata.version(name).split('+')[0]
        except metadata.PackageNotFoundError:
            return None
    result['torchVersionsReady'] = version('torch') == '2.14.1' and version('torchvision') == '0.29.1'
    try:
        import torch
        result['backend'] = 'CUDA' if torch.version.cuda else 'CPU'
        result['torchReady'] = (result['torchVersionsReady'] and result['backend'] == backend)
    except Exception as exc:
        result['problems'].append(f'PyTorch: {exc}')
    requirements = Path(__file__).with_name('requirements.txt').read_text().splitlines()
    result['requirementsReady'] = all(version(line.split('==')[0].split('[')[0]) == line.split('==')[1]
                                      for line in requirements if line.strip() and not line.startswith('#'))
    try:
        importlib.import_module('torch')
        importlib.import_module('torchvision')
        result['torchImportsReady'] = True
    except Exception as exc:
        result['problems'].append(f'Importaciones PyTorch: {exc}')
    try:
        for name in ('sentence_transformers', 'transformers', 'PIL'):
            importlib.import_module(name)
        from transformers.models.embedding_gemma2.processing_embedding_gemma2 import EmbeddingGemma2Processor
        result['requirementsImportsReady'] = True
    except Exception as exc:
        result['problems'].append(f'Importaciones: {exc}')
    result['importsReady'] = result['torchImportsReady'] and result['requirementsImportsReady']
    return result


if __name__ == '__main__':
    print(json.dumps(inspect(sys.argv[1]), ensure_ascii=True))
