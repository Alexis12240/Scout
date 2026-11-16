"""Read-only metadata comparison. Never emits settings values, paths or body text."""
import json
import pathlib
import sqlite3

base = pathlib.Path('C:/Users/alexis/AppData/Local/Scout')
backup = pathlib.Path('C:/Work/active/Scout/backups/2026-10-18_113536')
old = json.loads((base / 'settings.json.bak').read_text(encoding='utf-8-sig'))
new = json.loads((base / 'settings.json').read_text(encoding='utf-8-sig'))
result = {'settings_changed_fields_vs_bak': [k for k in sorted(set(old) | set(new)) if old.get(k) != new.get(k)], 'databases': {}}
for label, path in [('current', base / 'index.sqlite'), ('backup', backup / 'index.sqlite')]:
    connection = sqlite3.connect(path.as_uri() + '?mode=ro&immutable=1', uri=True)
    try:
        result['databases'][label] = {
            'bytes': path.stat().st_size,
            'catalog_tables': [row[0] for row in connection.execute("SELECT name FROM sqlite_master WHERE type='table' AND name LIKE 'catalog_%'")],
            'files': connection.execute('SELECT count(*) FROM files').fetchone()[0],
        }
    finally:
        connection.close()
print(json.dumps(result, indent=2))
