"""Validate the independent YumeCream history and the exact source release inventory."""
from pathlib import Path
import argparse
import hashlib
import os
import re
import runpy
import subprocess
import sys
import zipfile
from xml.etree import ElementTree

BASE = '63c42095092f089e36394f3e4b60aaeb74701346'
TREE = '52813c67be6ed6b859df193087ed033bd34f95fb'
# Keep the original artwork valid in historical commits. Check the reviewed
# replacement as one set, including the offline first-launch screenshot.
CLOUD_ART = {
    'src/Art/YumeCream-Cloud01.png': '8ccc4e94547029527400ddfd952b522e4d9ab166',
    'src/Art/YumeCream.ico': 'a92e9dd4be6414346344436fc237b662a9458b06',
    'docs/empty-library.png': '6b3f33281024cf0d186ac058d094c58fde98b602',
}
BINARY = {'src/Art/YumeCream-A4.png', 'licenses/MiSans-Agreement.pdf'} | set(CLOUD_ART)
# New screenshot files are allowed only after reviewing their complete pixel content.
SCREENSHOTS = {
    'docs/screenshots/home-light.png': 'ade1d9e80f08df3a81416ef6b8fbddaee1752494',
    'docs/screenshots/home-dark.png': '07fef53cfafd706bf52c61925ca35572b869b7fc',
    'docs/screenshots/library.png': '6987f93f014df822fc86d1f0fec4a270e2cfec38',
    'docs/screenshots/episodes.png': '0cb94a1b4c4cf7704ccd29fd91d3f85627ac7e35',
    'docs/screenshots/review.png': '42de35aab6ffaef918a0b7a9ea7d72ce8c202b67',
    'docs/screenshots/playback.png': '8f23e8387f94e6d67ecfeaf40b6618f3a6973aa2',
}
SPECIAL = {'LICENSE', '.gitattributes', '.gitignore', 'build/hooks/pre-push',
           '.github/workflows/windows.yml', 'src/packages.lock.json', 'build/native/lock.json',
           'build/native/payload.json'}
SUFFIXES = {'.cs', '.csproj', '.manifest', '.md', '.ps1', '.py', '.props', '.xaml',
            '.nsi', '.sh', '.txt'}
NOREPLY = re.compile(rb'(?:[a-z0-9+._\[\]-]+@users\.noreply\.github\.com|noreply@github\.com)', re.I)
MAIL = re.compile(rb'[a-z0-9+._\[\]-]+@[a-z0-9.-]+\.[a-z]{2,}', re.I)
# Reviewed historical proxy and download tests used literal dummy credentials.
# Any edit creates a new blob and must pass the full URL check.
LEGACY_URL_TESTS = {
    '4b06bd8d682ebb3b6fd64db25b50dd489f7a6051', 'e13868839e76ea1b66f6146c382d254a0797ebad',
    '713eeadf8922fb39cf04178259105b2a8bc30d62', '45cf88ea2ef162caf6d3564b4c5e77b3fa67c5ab',
    '1cbeb521735b9b83c190c6c4bc4b8d54cd09c670', '2b15a6c49a03446f616e55e77fd840182a97ae7e',
}
SECRET = re.compile(rb'gh[pousr]_[A-Za-z0-9_]{32,}|github_pat_[A-Za-z0-9_]{44,}|'
                    rb'-----BEGIN (?:(?:RSA |EC |OPENSSH |ENCRYPTED |DSA )?PRIVATE KEY|PGP PRIVATE KEY BLOCK)-----|'
                    rb'(?P<url>(?i:https?://[^/\s:@]+:[^/\s@]+@))|'
                    rb'(?i:[a-z]:[\\/]+(?:users|documents and settings)[\\/]+|/(?:home|Users)/[^/\s]+/)')
os.environ['GIT_NO_REPLACE_OBJECTS'] = '1'


def git(*args):
    return subprocess.check_output(['git', *args])


def require(test, message):
    if not test:
        raise SystemExit('Source check failed: ' + message)


def check_commits(tip):
    # Raw author/committer fields (no mailmap). Never echo a rejected address
    # or commit message into a terminal or a public workflow log.
    fields = git('log', '-z', '--format=%H%x00%ae%x00%ce%x00%B', tip).split(b'\0')
    require(fields.pop() == b'' and len(fields) % 4 == 0, 'unexpected commit metadata')
    for i in range(0, len(fields), 4):
        oid, author, committer, message = fields[i:i+4]
        short = oid[:10].decode('ascii')
        require(NOREPLY.fullmatch(author) and NOREPLY.fullmatch(committer),
                'use your GitHub noreply address for author and committer at ' + short)
        require(not SECRET.search(message) and all(NOREPLY.fullmatch(m) for m in MAIL.findall(message)),
                'review private information in the commit message at ' + short)


def files(revision):
    result = {}
    for record in git('ls-tree', '-rz', revision).rstrip(b'\0').split(b'\0'):
        header, raw = record.split(b'\t', 1)
        path = raw.decode('utf-8')
        mode, kind, oid = header.decode().split()
        require(kind == 'blob' and mode in ('100644', '100755'), 'link or submodule: ' + path)
        require(path in BINARY or path in SCREENSHOTS or path in SPECIAL or Path(path).suffix.lower() in SUFFIXES,
                'review file type: ' + path)
        require(not set(path.lower().split('/')) & {'data', 'bin', 'obj', '.work', '.tools',
                'dist', 'artifacts', 'backups', 'cache', 'shots', 'node_modules'}, 'local data: ' + path)
        result[path] = oid
    return result


def check_artwork(inventory, baseline):
    current = 'src/Art/YumeCream-Cloud01.png' in inventory
    if current:
        require('src/Art/YumeCream-A4.png' not in inventory and CLOUD_ART.keys() <= inventory.keys(),
                'incomplete or mixed icon set')
    for path in BINARY.intersection(inventory):
        expected = CLOUD_ART[path] if current and path in CLOUD_ART else baseline.get(path)
        require(inventory[path] == expected, 'review changed binary resource: ' + path)


def check(revision, archive=None):
    require(re.fullmatch(r'[0-9a-f]{40}', revision), 'expected a full object id')
    tip = git('rev-parse', '--verify', revision + '^{commit}').strip().decode()
    require(git('rev-parse', '--is-shallow-repository').strip() == b'false', 'full clone required')
    roots = git('rev-list', '--max-parents=0', tip).decode().splitlines()
    require(roots == [BASE], 'unrelated history or pre-migration tag')
    require(git('rev-parse', BASE + '^{tree}').strip().decode() == TREE, 'wrong base tree')
    check_commits(tip)
    baseline = files(BASE)
    seen = set(baseline.values())
    changed = {}
    for rev in git('rev-list', BASE + '..' + tip).decode().splitlines():
        inventory = files(rev)
        check_artwork(inventory, baseline)
        for path, oid in inventory.items():
            if path in SCREENSHOTS:
                require(oid == SCREENSHOTS[path], 'review changed screenshot: ' + path)
                continue
            if path in BINARY:
                continue
            if oid not in seen:
                changed[oid] = path
                seen.add(oid)
    if changed:
        data = subprocess.check_output(['git', 'cat-file', '--batch'],
                                      input=('\n'.join(changed) + '\n').encode())
        offset = 0
        for oid, path in changed.items():
            header = data.index(b'\n', offset)
            actual, kind, size = data[offset:header].decode().split()
            require(actual == oid and kind == 'blob' and int(size) < 2_000_000, 'review size: ' + path)
            offset = header + 1 + int(size)
            body = data[header+1:offset]
            offset += 1
            require(b'\0' not in body and all(oid in LEGACY_URL_TESTS and match.lastgroup == 'url'
                                              for match in SECRET.finditer(body)),
                    'binary, secret or profile path: ' + path)
            body.decode('utf-8-sig')
    inventory = files(tip)
    if archive:
        with zipfile.ZipFile(archive) as z:
            require(len(z.namelist()) == len(inventory) and
                    set(z.namelist()) == {'YumeCream/' + k for k in inventory}, 'archive file list')
            for path, oid in inventory.items():
                body = z.read('YumeCream/' + path)
                actual = hashlib.sha1(b'blob %d\0' % len(body) + body).hexdigest()
                require(actual == oid, 'archive differs from commit: ' + path)
    print(f'PASS verified source root and {len(inventory)} files at {tip}')


def check_database(directory):
    # Source-only checkouts must also be able to build without Git history.
    sources = runpy.run_path(str(Path(__file__).resolve().parent / 'database' / 'Sources.py'))
    for _, asset, expected in sources['PACKAGES'].values():
        if asset:
            path = directory / Path(asset).name
            require(path.is_file() and not path.is_symlink() and sources['sha'](path) == expected,
                    'unexpected database binary: ' + path.name)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    actions = parser.add_mutually_exclusive_group()
    actions.add_argument('--pre-push', action='store_true')
    actions.add_argument('--archive', type=Path)
    actions.add_argument('--database-dir', type=Path)
    args = parser.parse_args()
    if args.database_dir:
        check_database(args.database_dir)
    elif args.pre_push:
        for line in sys.stdin:
            _, local, ref, _ = line.split()
            require(ref.startswith(('refs/heads/', 'refs/tags/')), 'unknown ref type')
            require(not re.fullmatch(r'refs/tags/v0\.(?:1\.[0-4]|2\.[0-9])', ref), 'retired tag')
            if ref == 'refs/tags/v0.2.10':
                require(local == BASE, 'protected initial tag')
            if local != '0' * 40:
                check(local)
                tag = re.fullmatch(r'refs/tags/v(\d+\.\d+\.\d+)', ref)
                if tag:
                    for path in ('src/AnimeDesk.csproj', 'mini/YumeCream.Mini.csproj'):
                        project = ElementTree.fromstring(git('show', local + '^{commit}:' + path))
                        require(project.findtext('PropertyGroup/Version') == tag[1],
                                'release tag does not match the project version at this commit: ' + path)
    else:
        check(git('rev-parse', 'HEAD').strip().decode(), args.archive)
