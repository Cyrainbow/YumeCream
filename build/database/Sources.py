"""Collect pinned sources for YumeCream's five win-x64 database DLLs. No upstream code runs."""
import argparse
import hashlib
import json
import re
import subprocess
import tempfile
import zipfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from xml.etree import ElementTree


HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
WORK = ROOT / '.work/release-db-new'
VMR = '70751fcf866e05a69b085a8d9e233b5da81aef80'
EF = '39e202b6b11e054eb77cb36e1a78a07aa51eded3'
PCL = 'a89750630f7f00038489eb41952c6edd9d189f60'
SQLITE = 'be8d059e9a49089ab2dce5ed26dd87aaf598fdc5fbe0b107c0dd758464bcd5e3'
SOURCE_ID = f'2026-10-09 15:46:58 {SQLITE}'
SOURCES = {
    'source-manifest.json': (f'https://raw.githubusercontent.com/dotnet/dotnet/{VMR}/src/source-manifest.json',
                             '6ae16cc57fec06f16651ae191e40fae4d2bb6851a056b2a03d7543c62c43287d'),
    'efcore.zip': (f'https://codeload.github.com/dotnet/efcore/zip/{EF}',
                   '62a723e1f7db33479fcc280d54b45ff46607ed6f63c2bc222a0dc5b48fb6bee9'),
    'SQLitePCL.raw.zip': (f'https://codeload.github.com/ericsink/SQLitePCL.raw/zip/{PCL}',
                          '840d4e6234472fe42daa41f5cf0a9c19bccd3615d97b6623d2e1c3625763b29f'),
    'sqlite-src-3540000.zip': ('https://www.sqlite.org/2026/sqlite-src-3540000.zip',
                               '8847659821e0c5116bd14a94644c82ba932b2d9a05ac81af2e34af814aad7c58'),
    'sqlite-amalgamation-3540000.zip': ('https://www.sqlite.org/2026/sqlite-amalgamation-3540000.zip',
                                        '68e913b0fe8ec6b4e5f391c594a28872884e80d6cd042a1e50c957be46b5aa4d'),
}
# Signed .nupkg SHA-256, selected asset, DLL SHA-256. NuGet's lock contentHash is a different digest.
PACKAGES = {
    'Microsoft.Data.Sqlite': ('cb7b3e2f93f4835d03e3dbc49d43072115a831fa743a69b4ef09cce83ba51a89', '', ''),
    'Microsoft.Data.Sqlite.Core': ('d410ade3638a44449cd90ee01dd1db5c07f1cf1b0545ad8011682f7fe16e1d26',
        'lib/net8.0/Microsoft.Data.Sqlite.dll', 'c15fa4fed97d04389bc05b113666f3750034e5c56a2e7cf2baac6a89d0b9fc24'),
    'SQLitePCLRaw.bundle_e_sqlite3': ('68b2e8062a383bdce8a0bccac87d19493d2797fd5f8d2745b464644bbc076a3b',
        'lib/netstandard2.0/SQLitePCLRaw.batteries_v2.dll', '29c9cf3060789066682ba5fbf81dea584563e6ab60b5d9861c73ba8b29ed1142'),
    'SQLitePCLRaw.core': ('699d899a12951f8a790cff8cfd03bc4bb4ca5b8b069f8fa3ca1e8d6a5c19360b',
        'lib/netstandard2.0/SQLitePCLRaw.core.dll', 'e60e22452ba79c306a59ecc01a97c29bafe69d9fa612f40253852ed450ad27e8'),
    'SQLitePCLRaw.lib.e_sqlite3': ('b7e9e18df72c812df2c4769b6ab685de0447f8080f39c5a28ab11145d79a36f0',
        'runtimes/win-x64/native/e_sqlite3.dll', 'b082e8a72ad4ce908234eac970b09b7d328d16157cec34a3ebccfd9dfe2221c6'),
    'SQLitePCLRaw.provider.e_sqlite3': ('d870df546696a372330d592e462fa48d81dccd21ba38277495112905f2147869',
        'lib/net6.0-windows7.0/SQLitePCLRaw.provider.e_sqlite3.dll',
        '04d57c32e7f780a9040776b8b0dc6ba59d42dfcc9363521ac4fd6b800b6de500'),
}
# SHA-256 of sorted "sha256  path\n" lines for the retained upstream files.
SOURCE_TREE = 'b35ff5443bb0ed500f05b4bf437bc76e6b6712e4bd85af2d22f2ec0f6eecfa4d'


def check(ok, message):
    if not ok:
        raise ValueError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def sha(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def fetch(path, url, expected, offline):
    if path.is_file() and sha(path) == expected:
        return path
    check(not offline, f'Missing or corrupt offline input: {path.name}')
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as tmp:
        part = Path(tmp.name)
    try:
        subprocess.run(['curl.exe', '--disable', '-fsSL', '--proto', '=https', '--proto-redir', '=https',
                        '--max-redirs', '4', '--connect-timeout', '15', '--max-time', '180',
                        '--retry', '2', '--max-filesize', '40000000', '-o', str(part), url], check=True)
        check(sha(part) == expected, f'Upstream checksum mismatch: {path.name}')
        part.replace(path)
    finally:
        part.unlink(missing_ok=True)
    return path


def index(version):
    lock = (ROOT / 'src/packages.lock.json').read_bytes()
    check(digest(lock) == '7d7e6b458d09383933990038a3b9dad37ebd996363e552733874bfa1cfcd28fe',
          'NuGet lock changed. Review database pins.')
    deps = json.loads(lock)['dependencies']['net10.0-windows7.0']
    packages = {}
    for name, (checksum, asset, dll) in PACKAGES.items():
        v = deps[name]['resolved']
        path = f'{name.lower()}/{v}/{name.lower()}.{v}.nupkg'
        packages[name] = dict(version=v, url=f'https://api.nuget.org/v3-flatcontainer/{path}',
                              sha256=checksum, asset=asset, dll_sha256=dll)
    return dict(version=version, runtime='win-x64', packages=packages, source_id=SOURCE_ID,
                efcore=EF, dotnet=VMR, sqlitepclraw_candidate=PCL, source_tree_sha256=SOURCE_TREE,
                upstream={k: dict(url=url, sha256=h) for k, (url, h) in SOURCES.items()})


def include(folder, name):
    # Keep build inputs, omit unrelated artwork, sample DBs, signed binaries and strong-name keys.
    if folder == 'efcore':
        if name.endswith(('.yml', 'Get-GitHubAppToken.ps1')) or name.startswith('eng/common/pipelines/'):
            return False
        return ('/' not in name or name.startswith(('eng/', 'rulesets/', 'src/Directory.Build.',
                'src/Microsoft.Data.Sqlite.Core/', 'src/Microsoft.Data.Sqlite/', 'src/Shared/')))
    if folder == 'SQLitePCL.raw':
        return ('/' not in name or name.startswith(('build/', 'version_stamp/', 'gen_lib_nuspecs/',
                'gen_providers/', 'src/global.json', 'src/SQLitePCLRaw.core/', 'src/SQLitePCLRaw.bundle_e_sqlite3/',
                'src/SQLitePCLRaw.provider.e_sqlite3/', 'src/SQLitePCLRaw.lib.e_sqlite3/', 'src/providers/',
                'src/common/batteries_v2.cs', 'src/msbuild_bundle_fragments/e_sqlite3_')))
    return not name.startswith(('art/', 'test/', 'AGENTS.md')) and not name.endswith('.vsix')


def collect(args, info):
    jobs = [(args.cache / k, url, h, args.offline) for k, (url, h) in SOURCES.items()]
    for item in info['packages'].values():
        url = item['url']
        path = args.cache / url.split('/')[-1] if not args.packages else args.packages.joinpath(*url.split('/')[-3:])
        jobs.append((path, url, item['sha256'], args.offline or bool(args.packages)))
    with ThreadPoolExecutor(max_workers=5) as pool:
        paths = iter(list(pool.map(lambda job: fetch(*job), jobs)))
    manifest = next(paths).read_bytes()
    rows = json.loads(manifest)['repositories']
    check([r['commitSha'] for r in rows if r['path'] == 'efcore'] == [EF], 'VMR mapping changed')
    files = {'metadata/source-manifest.json': manifest}
    for folder in ('efcore', 'SQLitePCL.raw', 'sqlite-src-3540000', 'sqlite-amalgamation-3540000'):
        with zipfile.ZipFile(next(paths)) as z:
            commit = {'efcore': EF, 'SQLitePCL.raw': PCL}.get(folder)
            if commit:
                check(z.comment == commit.encode(), f'Wrong upstream commit: {folder}')
            for k in z.namelist():
                if not k.endswith('/'):
                    name = k.split('/', 1)[1]
                    if include(folder, name):
                        files[f'{folder}/{name}'] = z.read(k)
    check(files['sqlite-src-3540000/manifest.uuid'].strip() == SQLITE.encode()
          and SOURCE_ID.encode() in files['sqlite-amalgamation-3540000/sqlite3.c'], 'SQLite source mismatch')
    check(b'<FileVersion>2.1.14.3207</FileVersion>' in files['SQLitePCL.raw/Directory.Build.props'],
          'SQLitePCL.raw version mismatch')
    for name, item in info['packages'].items():
        with zipfile.ZipFile(next(paths)) as z:
            spec = z.read(f'{name}.nuspec')
            files[f'metadata/{name}.nuspec'] = spec
            meta = ElementTree.fromstring(spec).find('{*}metadata')
            check(meta.findtext('{*}id') == name and meta.findtext('{*}version') == item['version'], name)
            if name.startswith('Microsoft.'):
                check(meta.find('{*}repository').get('commit') == VMR, 'Wrong dotnet commit')
            if item['asset']:
                dll = z.read(item['asset'])
                check(digest(dll) == item['dll_sha256'], f'Wrong DLL: {name}')
                if name == 'SQLitePCLRaw.lib.e_sqlite3':
                    check(SOURCE_ID.encode() in dll, 'SQLite DLL source ID mismatch')
    return files


def sums(files):
    return ''.join(f'{digest(data)}  {name}\n' for name, data in sorted(files.items())).encode()


def metadata(info):
    return {'README.md': (HERE / 'README.md').read_bytes(),
            # The SQLite source tree includes GNU config.guess and config.sub.
            'COPYING-GPL-3.0.txt': (ROOT / 'LICENSE').read_bytes(),
            'sources.json': (json.dumps(info, ensure_ascii=False, indent=2) + '\n').encode(),
            'packages.lock.json': (ROOT / 'src/packages.lock.json').read_bytes()}


def verify(path, info):
    with zipfile.ZipFile(path) as z:
        check(len(z.namelist()) == len(set(z.namelist())) and len(z.namelist()) < 5000
              and sum(i.file_size for i in z.infolist()) < 100_000_000, 'Unexpected ZIP inventory')
        files = {n: z.read(n) for n in z.namelist()}
    check(files.pop('SHA256SUMS.txt') == sums(files), 'Mismatched SHA256SUMS')
    for name, data in metadata(info).items():
        check(files.pop(name) == data, f'Wrong metadata: {name}')
    check(digest(sums(files)) == SOURCE_TREE, 'Mismatched upstream source tree')


def write(output, info, files):
    check(digest(sums(files)) == SOURCE_TREE, 'Review changed source tree before packaging')
    files.update(metadata(info))
    files['SHA256SUMS.txt'] = sums(files)
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=output.parent, delete=False) as tmp:
        part = Path(tmp.name)
    try:
        with zipfile.ZipFile(part, 'w') as z:
            for name, data in sorted(files.items()):
                z.writestr(zipfile.ZipInfo(name), data, compress_type=zipfile.ZIP_DEFLATED)
        verify(part, info)
        part.replace(output)
    finally:
        part.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--version', required=True)
    parser.add_argument('--packages', type=Path, help='Use only this local NuGet global packages directory')
    parser.add_argument('--cache', type=Path, default=WORK / 'cache')
    parser.add_argument('--offline', action='store_true')
    parser.add_argument('--portable', type=Path, action='append', default=[])
    dest = parser.add_mutually_exclusive_group()
    dest.add_argument('--verify-index', type=Path)
    dest.add_argument('--output', type=Path, default=WORK)
    args = parser.parse_args()
    if not re.fullmatch(r'[0-9]+(?:\.[0-9]+){2}(?:-[\w.-]+)?', args.version):
        parser.error('Expected a release version such as 0.2.12')
    info = index(args.version)
    for path in args.portable:
        with zipfile.ZipFile(path) as z:
            for _, asset, expected in PACKAGES.values():
                if asset:
                    dll = Path(asset).name
                    entries = [i for i in z.infolist() if Path(i.filename).name.lower() == dll.lower()]
                    check(len(entries) == 1 and entries[0].file_size < 5_000_000
                          and digest(z.read(entries[0])) == expected, f'Wrong portable DLL: {dll}')
        print(f'5 database DLLs verified in {path.name}')
    if args.verify_index:
        output = args.verify_index
        verify(output, info)
    else:
        output = args.output
        if output.suffix.lower() != '.zip' or output.is_dir():
            output /= f'YumeCream-{args.version}-DatabaseSources.zip'
        write(output, info, collect(args, info))
    print(f'{sha(output)}  {output} ({output.stat().st_size} bytes)')


if __name__ == '__main__':
    main()
