"""Fingerprint a published candidate and the actual dirty source snapshot."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
from datetime import datetime, timezone

parser = argparse.ArgumentParser()
parser.add_argument('candidate')
parser.add_argument('--validation-report', default='docs/VALIDACION_SECCION_1_LOCAL_18.md')
parser.add_argument('--personal-data-modified', action='store_const', const=True, default=None)
args = parser.parse_args()
root = Path(__file__).resolve().parents[1]
candidate = root / 'candidates' / args.candidate
if not candidate.is_dir() or not (candidate / 'Scout.exe').is_file():
    raise ValueError('Published candidate missing')
if candidate.resolve().parent != (root / 'candidates').resolve():
    raise ValueError('Candidate must be a direct child of candidates')

def describe(path, relative_to):
    return {'path': path.relative_to(relative_to).as_posix(), 'sha256': hashlib.sha256(path.read_bytes()).hexdigest().upper(), 'bytes': path.stat().st_size}

extensions = {'.cs', '.csproj', '.xaml', '.py', '.json', '.rs', '.toml', '.lock', '.ps1', '.props', '.targets', '.png', '.ico', '.svg', '.ttf', '.otf'}
sources = []
for folder in ['src', 'semantic', 'native', 'tools', 'tests']:
    for path in (root / folder).rglob('*'):
        if path.is_file() and path.suffix.lower() in extensions and not set(path.relative_to(root).parts).intersection({'bin', 'obj', 'target', '__pycache__'}):
            sources.append(describe(path, root))
sources.sort(key=lambda item: item['path'])
fingerprint = hashlib.sha256(json.dumps(sources, sort_keys=True, separators=(',', ':')).encode()).hexdigest().upper()
artifacts = [describe(path, candidate) for path in sorted(candidate.rglob('*')) if path.is_file() and path.name != 'build-manifest.json']
manifest = {
    'candidate': args.candidate, 'version': '0.11.1', 'generated_utc': datetime.now(timezone.utc).isoformat(),
    'head': subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=root, text=True).strip(),
    'source_tree_dirty': bool(subprocess.check_output(['git', 'status', '--porcelain'], cwd=root, text=True).strip()),
    'activated': False, 'deployment': 'Framework-dependent Windows x64 apphost; .NET Desktop Runtime 10 required',
    'rust_identity': {'abi': 1, 'crate_version': '0.1.0', 'toolchain_verified': 'rustc 1.97.1 x86_64-pc-windows-msvc', 'no_speedup_claim': True},
    'personal_data_modified_during_this_increment': args.personal_data_modified,
    'earlier_isolation_incident_report': 'docs/VALIDACION_SECCION_1_LOCAL_18.md',
    'validation_report': args.validation_report,
    'source_fingerprint': fingerprint, 'source_files': sources, 'artifacts': artifacts,
}
(candidate / 'build-manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
print(json.dumps({'candidate': args.candidate, 'source_files': len(sources), 'artifacts': len(artifacts), 'source_fingerprint': fingerprint}))
