"""Create and fully verify a new ZIP from a prepared, immutable Scout delivery.

No installation, source deletion, profile access or network operation is performed.
"""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import stat
import zipfile


def sha(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def files(root):
    selected = []
    seen = set()
    for path in sorted(root.rglob('*')):
        if path.is_symlink() or path.stat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise ValueError('Delivery contains a link: ' + str(path))
        if not path.is_file():
            continue
        relative = path.relative_to(root).as_posix()
        key = relative.casefold()
        if key in seen:
            raise ValueError('Ambiguous delivery path: ' + relative)
        seen.add(key)
        if relative != 'SHA256SUMS.txt':
            selected.append((relative, path))
    return selected


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path)
    parser.add_argument('zip', type=Path)
    args = parser.parse_args()
    root = args.directory.resolve(strict=True)
    target = args.zip.absolute()
    if not root.is_dir() or target.exists() or target.is_relative_to(root):
        raise ValueError('Use an existing directory and a new ZIP outside it')
    selected = files(root)
    expected = {name: sha(path) for name, path in selected}
    sums = root / 'SHA256SUMS.txt'
    with sums.open('x', encoding='utf-8', newline='\n') as output:
        output.writelines(value + '  ' + name + '\n' for name, value in expected.items())
    expected['SHA256SUMS.txt'] = sha(sums)
    selected.append(('SHA256SUMS.txt', sums))
    target.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(target, 'x', compression=zipfile.ZIP_DEFLATED, compresslevel=3, allowZip64=True) as package:
        for name, path in selected:
            package.write(path, root.name + '/' + name)
    # Read every decompressed byte and check both CRC and its expected SHA-256.
    with zipfile.ZipFile(target) as package:
        if len(package.infolist()) != len(expected):
            raise ValueError('Unexpected ZIP entry count')
        for entry in package.infolist():
            relative = PurePosixPath(entry.filename)
            if relative.is_absolute() or '..' in relative.parts or relative.parts[0] != root.name:
                raise ValueError('Unsafe ZIP path')
            name = '/'.join(relative.parts[1:])
            with package.open(entry) as stream:
                observed = hashlib.file_digest(stream, 'sha256').hexdigest()
            if observed != expected[name]:
                raise ValueError('ZIP content mismatch: ' + name)
    report = dict(Zip=str(target), Sha256=sha(target), Bytes=target.stat().st_size,
                  Files=len(expected), UncompressedBytes=sum(path.stat().st_size for _, path in selected),
                  EveryEntryCrcAndSha256Verified=True, Installed=False, Core01Accepted=False)
    target.with_suffix(target.suffix + '.sha256').write_text(report['Sha256'] + '  ' + target.name + '\n', encoding='ascii')
    target.with_suffix(target.suffix + '.verification.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    print(json.dumps(report, indent=2))


if __name__ == '__main__':
    main()
