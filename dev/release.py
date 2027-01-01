#!/usr/bin/env python3
"""Prepares a release. The workflow in .github/workflows/release.yml runs these steps in this order.

  release.py check VERSION           the version, the changelog and the manifest fit together
  release.py pack VERSION DLLS OUT   zips the plugin from a publish folder, prints the path
  release.py notes VERSION           prints the release notes
  release.py manifest VERSION ZIP    adds the version to manifest.json
"""
import datetime
import hashlib
import json
import pathlib
import re
import sys
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
MANIFEST = ROOT / 'manifest.json'
TARGET_ABI = '12.4.0.0'
DLLS = ('Jellyfin.Plugin.Jellyferry.dll', 'Jellyferry.Core.dll')


def notes(version):
    """The section of the changelog. Its first paragraph is what Jellyfin shows in the plugin list."""
    text = (ROOT / 'CHANGELOG.md').read_text(encoding='utf-8')
    found = re.search(r'^## ' + re.escape(version) + r'\n(.*?)(?=^## |\Z)', text, re.M | re.S)
    if not found or not found.group(1).strip():
        sys.exit(f'CHANGELOG.md has no section "## {version}".')
    return found.group(1).strip()


def load():
    return json.loads(MANIFEST.read_text(encoding='utf-8'))


def zip_name(version):
    return f'jellyferry_{version}.0.zip'


def check(version):
    if not re.fullmatch(r'\d+\.\d+\.\d+', version):
        sys.exit(f'"{version}" is not a version like 1.2.3.')
    built = set(re.findall(r'Version>([\d.]+)<', (ROOT / 'Directory.Build.props').read_text(encoding='utf-8')))
    if built != {version + '.0'}:
        sys.exit(f'Directory.Build.props says {", ".join(sorted(built))}, not {version}.0.')
    newest = load()[0]['versions'][0]['version']
    if tuple(map(int, newest.split('.'))) >= tuple(map(int, (version + '.0').split('.'))):
        sys.exit(f'The manifest already offers {newest}.')
    notes(version)


def pack(version, source, target):
    path = pathlib.Path(target) / zip_name(version)
    path.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(path, 'w', zipfile.ZIP_DEFLATED) as package:
        for name in DLLS:
            package.write(pathlib.Path(source) / name, name)
    print(path)


def entry(version, package, url):
    return {
        'version': version + '.0',
        'changelog': ' '.join(notes(version).split('\n\n')[0].split()).replace('**', ''),
        'targetAbi': TARGET_ABI,
        'sourceUrl': url,
        'checksum': hashlib.md5(pathlib.Path(package).read_bytes()).hexdigest(),
        'timestamp': datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ'),
    }


def manifest(version, package):
    found = load()
    if any(v['version'] == version + '.0' for v in found[0]['versions']):
        sys.exit(f'The manifest already offers {version}.')
    url = f'https://github.com/fbarker92/jellyferry/releases/download/v{version}/{zip_name(version)}'
    found[0]['versions'].insert(0, entry(version, package, url))
    MANIFEST.write_text(json.dumps(found, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')


if __name__ == '__main__':
    commands = {'check': check, 'pack': pack, 'manifest': manifest, 'notes': lambda version: print(notes(version))}
    if len(sys.argv) < 3 or sys.argv[1] not in commands:
        sys.exit(__doc__)
    commands[sys.argv[1]](*sys.argv[2:])
