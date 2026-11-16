"""Compare closed backup snapshots without opening live databases or printing text."""
import argparse
import json
from pathlib import Path
import sqlite3

parser = argparse.ArgumentParser()
parser.add_argument('before', type=Path)
parser.add_argument('after', type=Path)
parser.add_argument('--report', required=True, type=Path)
args = parser.parse_args()
before, after = args.before.resolve(), args.after.resolve()
connection = sqlite3.connect((after / 'index.sqlite').as_uri() + '?mode=ro&immutable=1', uri=True)
try:
    connection.execute('ATTACH DATABASE ? AS prior', ((before / 'index.sqlite').as_uri() + '?mode=ro&immutable=1',))
    scalar = lambda sql: connection.execute(sql).fetchone()[0]
    result = {
        'scope': 'Read-only comparison of closed snapshots; no filenames or document text emitted',
        'before_files': scalar('SELECT count(*) FROM prior.files'),
        'after_files': scalar('SELECT count(*) FROM main.files'),
        'prior_paths_missing': scalar('SELECT count(*) FROM prior.files o LEFT JOIN main.files n ON n.path=o.path COLLATE NOCASE WHERE n.id IS NULL'),
        'new_paths': scalar('SELECT count(*) FROM main.files n LEFT JOIN prior.files o ON o.path=n.path COLLATE NOCASE WHERE o.id IS NULL'),
        'existing_body_changed': scalar('SELECT count(*) FROM prior.files o JOIN main.files n ON n.path=o.path COLLATE NOCASE WHERE n.body IS NOT o.body'),
        'existing_ids_changed': scalar('SELECT count(*) FROM prior.files o JOIN main.files n ON n.path=o.path COLLATE NOCASE WHERE n.id IS NOT o.id'),
    }
finally:
    connection.close()
old_manifest = {r['Name']: r for r in json.loads((before / 'manifest.json').read_text(encoding='utf-8-sig'))}
new_manifest = {r['Name']: r for r in json.loads((after / 'manifest.json').read_text(encoding='utf-8-sig'))}
result['semantic_database_hashes_unchanged'] = all(old_manifest[n]['SHA256'] == new_manifest[n]['SHA256'] for n in old_manifest if n.startswith('semantic') and n.endswith('.sqlite'))
settings = json.loads((after / 'settings.json').read_text(encoding='utf-8-sig'))
settings_bak = json.loads((after / 'settings.json.bak').read_text(encoding='utf-8-sig'))
result['settings_values_match_immediate_bak'] = settings == settings_bak
args.report.parent.mkdir(parents=True, exist_ok=True)
args.report.write_text(json.dumps(result, indent=2) + '\n', encoding='utf-8')
print(json.dumps(result, indent=2))
