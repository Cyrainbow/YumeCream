"""Build local Windows x64 player libraries in a clean MSYS2 tree without installing tools."""
import argparse
import ctypes
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import zstandard

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
LOCK = json.loads((HERE / 'lock.json').read_text('utf-8'))
UCRT = 'mingw-w64-ucrt-x86_64-'


def sha(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def download(url, target, expected, offline):
    if target.exists() and sha(target) == expected:
        return
    if offline:
        raise RuntimeError(f'Offline cache missing or invalid: {target.name}')
    target.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=target.parent, delete=False) as f:
        tmp = Path(f.name)
    try:
        sites = [url]
        origin = 'https://repo.msys2.org/'
        if url.startswith(origin):
            sites.extend(host + url[len(origin):] for host in (
                'https://mirror.msys2.org/', 'https://mirrors.dotsrc.org/msys2/',
                'https://mirrors.tuna.tsinghua.edu.cn/msys2/'))
        for site in sites:
            p = subprocess.run(['curl.exe', '--disable', '-fsSL', '--proto', '=https',
                                '--proto-redir', '=https', '--max-redirs', '4', '--max-filesize', '300000000',
                                '--connect-timeout', '15', '--max-time', '300',
                                '--retry', '2', '-o', str(tmp), site])
            if p.returncode == 0 and sha(tmp) == expected:
                os.replace(tmp, target)
                return
        raise RuntimeError(f'Cannot retrieve pinned archive: {target.name}')
    finally:
        tmp.unlink(missing_ok=True)


def fetch(cache, offline):
    jobs = []
    for name, info in LOCK['sources'].items():
        jobs.append((info['url'], cache / (name + '.tar.gz'), info['sha256'], offline))
    for pkg in LOCK['packages']:
        folder = 'mingw/ucrt64' if pkg['name'].startswith(UCRT) else 'msys/x86_64'
        jobs.append((f"https://repo.msys2.org/{folder}/{pkg['file']}",
                     cache / 'archives' / pkg['file'], pkg['sha256'], offline))
    with ThreadPoolExecutor(8) as pool:
        list(pool.map(lambda job: download(*job), jobs))


def member_path(root, name):
    relative = Path(name)
    if (not relative.parts or relative.anchor or '..' in relative.parts
            or ':' in name or relative.is_reserved()):
        raise ValueError(f'Unsafe archive member {name}')
    return root / relative


def copy_member(archive, member, destination):
    destination.parent.mkdir(parents=True, exist_ok=True)
    with destination.open('wb') as stream:
        shutil.copyfileobj(archive.extractfile(member), stream)


def package_contents(cache, pkg):
    path = cache / 'archives' / pkg['file']
    with path.open('rb') as source, zstandard.ZstdDecompressor().stream_reader(source) as stream:
        with tarfile.open(fileobj=stream, mode='r|') as archive:
            for m in archive:
                if m.name.startswith(('usr/', 'etc/', 'ucrt64/')):
                    yield archive, m


def prepare(cache, tree):
    for name in LOCK['sources']:
        with tarfile.open(cache / (name + '.tar.gz')) as archive:
            for m in archive:
                if not m.isfile():
                    continue
                relative = m.name.split('/', 1)[1]
                if name == 'meson' and not relative.startswith(('mesonbuild/', 'meson.py')):
                    continue
                copy_member(archive, m, member_path(tree / name, relative))
    # Only unpack files, never run package install scripts or create symlinks.
    links = []
    for pkg in LOCK['packages']:
        for archive, m in package_contents(cache, pkg):
            if m.isfile():
                copy_member(archive, m, member_path(tree, m.name))
            elif m.islnk():
                links.append((member_path(tree, m.name), member_path(tree, m.linkname)))
    for dest, source in links:
        dest.parent.mkdir(parents=True, exist_ok=True)
        if not dest.exists():
            os.link(source, dest)
    for folder in ['home', 'tmp', 'core']:
        (tree / folder).mkdir(exist_ok=True)


def short_path(path):
    buf = ctypes.create_unicode_buffer(32768)
    count = ctypes.windll.kernel32.GetShortPathNameW(str(path), buf, len(buf))
    if count <= 0 or count >= len(buf) or ' ' in buf.value or not buf.value.isascii():
        raise RuntimeError('Use --temp with an ASCII path without spaces, e.g. D:/build-temp')
    return Path(buf.value)


def build_env(tree, jobs):
    env = os.environ.copy()
    for key in ['CFLAGS', 'CPPFLAGS', 'CXXFLAGS', 'LDFLAGS', 'LIB', 'INCLUDE', 'CC', 'CXX',
                'MSYS', 'PYTHONPATH', 'BASH_ENV', 'MAKEFLAGS', 'PKG_CONFIG_LIBDIR', 'CONFIG_SITE']:
        env.pop(key, None)
    paths = [tree / 'core/bin', tree / 'ucrt64/bin', tree / 'usr/bin', Path(sys.executable).parent,
             Path(env['SYSTEMROOT']) / 'System32', Path(env['SYSTEMROOT'])]
    env.update(PATH=os.pathsep.join(map(str, paths)), HOME=str(tree / 'home'), MSYSTEM='UCRT64',
               LC_ALL='C', LANG='C', PYTHONDONTWRITEBYTECODE='1', JOBS=str(jobs),
               TMP=str(tree / 'tmp'), TEMP=str(tree / 'tmp'), TMPDIR='/tmp',
               PKG_CONFIG=str(tree / 'ucrt64/bin/pkg-config.exe'),
               PKG_CONFIG_PATH=os.pathsep.join(str(tree / sub / 'lib/pkgconfig') for sub in ['core', 'ucrt64']))
    return env


def ffmpeg(tree, jobs):
    shutil.copyfile(HERE / 'ffmpeg.sh', tree / 'ff.sh')
    subprocess.run([tree / 'usr/bin/bash.exe', '--noprofile', '--norc', '/ff.sh'],
                   cwd=tree, env=build_env(tree, jobs), check=True)


def mpv(tree, jobs):
    env = build_env(tree, jobs)
    meson = [sys.executable, 'meson/meson.py']
    # An inline assertion in libplacebo expands __FILE__ as a UTF-16 string.
    # Map both the 8.3 and expanded compiler include paths, including spaces.
    roots = [tree.as_posix(), tree.resolve().as_posix()]
    maps = ["'-ffile-prefix-map=" + p + "=/build'" for p in roots]
    (tree / 'native.ini').write_text(
        "[binaries]\npython3 = '" + Path(sys.executable).as_posix() + "'\n"
        "[built-in options]\nc_args = [" + ", ".join(maps) + "]\n", encoding='utf-8')
    features = ['win32-threads', 'wasapi', 'shaderc', 'spirv-cross', 'd3d11', 'd3d-hwaccel',
                'direct3d', 'd3d9-hwaccel', 'iconv', 'lcms2', 'zlib']
    options = ['--buildtype=release', '--wrap-mode=nodownload', '--native-file=native.ini',
               # mpv embeds its prefix verbatim. Never use a developer's profile path.
               '--prefix=C:/YumeCream', '-Ddefault_library=shared',
               '-Dauto_features=disabled', '-Dgpl=true', '-Dcplayer=false', '-Dlibmpv=true',
               '-Dbuild-date=false', '-Dgl=disabled', '-Dstrip=true',
               '-Dc_link_args=-Wl,--no-insert-timestamp']
    options += [f'-D{feature}=enabled' for feature in features]
    for args in [['setup', 'mpbuild', 'mpv', *options],
                 ['compile', '-C', 'mpbuild', '-j', str(jobs)]]:
        subprocess.run([*meson, *args], cwd=tree, env=env, check=True)
    # The prefix is only a stable metadata value. Do not install to it.
    shutil.copyfile(tree / 'mpbuild/libmpv-2.dll', tree / 'core/bin/libmpv-2.dll')


def imports(path):
    import pefile
    directories = ['IMAGE_DIRECTORY_ENTRY_IMPORT', 'IMAGE_DIRECTORY_ENTRY_DELAY_IMPORT']
    with pefile.PE(str(path), fast_load=True) as pe:
        if pe.FILE_HEADER.Machine != 0x8664:
            raise RuntimeError(f'Expected x64 DLL: {path.name}')
        pe.parse_data_directories(directories=[pefile.DIRECTORY_ENTRY[d] for d in directories])
        return sorted({item.dll.decode('ascii').lower()
                       for directory in ('DIRECTORY_ENTRY_IMPORT', 'DIRECTORY_ENTRY_DELAY_IMPORT')
                       for item in getattr(pe, directory, [])})


def dependencies(tree):
    local = tree / 'core/bin'
    external = tree / 'ucrt64/bin'
    queue = ['libmpv-2.dll']
    files, graph, system = {}, {}, set()
    while queue:
        name = queue.pop()
        if name in files or name in system:
            continue
        if Path(name).name != name or not name.endswith('.dll'):
            raise RuntimeError('Invalid DLL import ' + name)
        source = local / name
        if not source.exists():
            source = external / name
        if not source.exists():
            windows = Path(os.environ['SystemRoot']) / 'System32'
            if name.startswith(('api-ms-win-', 'ext-ms-win-')) or (windows / name).is_file():
                system.add(name)
                continue
            raise RuntimeError('Unresolved import ' + name)
        if name.startswith(('msys-', 'libdvd', 'libx264', 'libx265', 'libcrypto', 'libssl')):
            raise RuntimeError('Unexpected dependency ' + name)
        files[name] = source
        graph[name] = imports(source)
        queue.extend(graph[name])
    return files, graph, sorted(system)


def notices(cache, tree, out, files):
    folder = out / 'licenses'
    folder.mkdir()
    for base, filenames in {
        'mpv': ['Copyright', 'LICENSE.GPL', 'LICENSE.LGPL'],
        'ffmpeg': ['LICENSE.md', 'COPYING.GPLv2', 'COPYING.GPLv3', 'COPYING.LGPLv2.1', 'COPYING.LGPLv3']
    }.items():
        for f in filenames:
            shutil.copyfile(tree / base / f, folder / (base + '-' + f + '.txt'))
    shutil.copytree(HERE / 'notices', folder / 'supplementary')
    wanted = {n for n, p in files.items() if p.parent == tree / 'ucrt64/bin'}
    # Include the CRT linked at compile time, and shaderc's static dependencies.
    extras = {'crt', 'headers', 'glslang', 'spirv-tools'}
    selected = []
    for pkg in LOCK['packages']:
        if not pkg['name'].startswith(UCRT):
            continue
        name = pkg['name'][len(UCRT):]
        matched, texts = [], {}
        for archive, m in package_contents(cache, pkg):
            if not m.isfile():
                continue
            dll = Path(m.name).name.lower()
            if m.name.startswith('ucrt64/bin/') and dll in wanted:
                if hashlib.sha256(archive.extractfile(m).read()).hexdigest() != sha(files[dll]):
                    raise RuntimeError('Wrong runtime binary ' + dll)
                matched.append(dll)
            if m.name.startswith('ucrt64/share/licenses/'):
                texts[m.name.split('licenses/', 1)[1]] = archive.extractfile(m).read()
        if not matched and name not in extras:
            continue
        wanted.difference_update(matched)
        if not texts and name != 'libass':
            raise RuntimeError('Missing package license for ' + name)
        for relative, data in texts.items():
            path = member_path(folder / 'msys2', relative)
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
        selected.append(dict(**pkg, dlls=matched,
            recipe=f"https://repo.msys2.org/mingw/sources/{pkg['base']}-{pkg['version']}.src.tar.zst"))
    if wanted:
        raise RuntimeError(f'No matching package for {wanted}')
    msg = ['YumeCream Windows playback libraries - see the matching CoreSources.zip for sources and build recipes.',
           'Original mpv and FFmpeg source archives are identified by their pinned SHA-256.',
           'MSYS2 entries below identify binary packages and source recipes, not a full source offer.',
           'The glslang and spirv-tools licenses supplement the shaderc notices. The toolchain',
           'packages alone do not establish all revisions used to compile shaderc.',
           'Portions of this software are copyright © 2026 The FreeType Project (https://freetype.org). All rights reserved.',
           'This software is based in part on the work of the Independent JPEG Group.', '']
    for pkg in selected:
        msg += [pkg['name'] + ' ' + pkg['version'], ' · '.join(pkg['licenses']), pkg['recipe'],
                ' '.join(pkg['dlls']), '']
    (folder / 'INDEX.txt').write_text('\n'.join(msg), encoding='utf-8')
    return selected


def check_build_paths(path, tree, profile):
    raw = path.read_bytes()
    data = raw.lower()
    # The reviewed MSYS2 Rust binary was built on the same type of hosted VM.
    # Ignore only its original Cargo registry prefix in the in-memory scan.
    # The distributed bytes and the checks for our own builds remain unchanged.
    if path == tree / 'ucrt64/bin/libdovi.dll':
        expected = '255dfd14064465c5ec0b209e5b76d71dc38baeb123b9ea03600c5848474d70e2'
        if hashlib.sha256(raw).hexdigest() != expected:
            raise RuntimeError('Unreviewed MSYS2 libdovi.dll')
        cargo = b'\\'.join((b'c:', b'users', b'runneradmin', b'.cargo', b'registry', b'src', b'index.crates.io-'))
        data = data.replace(cargo, b'<upstream-crate>')
    if re.search(rb'[a-z]:[\\/]users[\\/]', data.replace(b'\0', b'')):
        raise RuntimeError(f'Windows profile path detected in {path.name}')
    for marker in ('ycbuild-', str(tree).lower(), str(tree.resolve()).lower(), profile.lower()):
        for enc in ('utf-8', 'utf-16le'):
            if marker.encode(enc) in data or marker.replace('\\', '/').encode(enc) in data:
                raise RuntimeError(f'Local path detected in {path.name}')


def stage(cache, tree, out):
    config = (tree / 'ffmpeg/config.h').read_text('utf-8')
    components = (tree / 'ffmpeg/config_components.h').read_text('utf-8')
    check = {'GPL':1, 'VERSION3':1, 'NONFREE':0, 'LIBDAV1D':1, 'D3D11VA':1, 'DXVA2':1,
             'NETWORK':0, 'LIBX264':0, 'LIBX265':0, 'LIBDVDREAD':0, 'LIBDVDNAV':0,
             'PNG_ENCODER':1, 'MJPEG_ENCODER':1, 'HEVC_DECODER':1, 'H264_DECODER':1}
    for k, v in check.items():
        if f'#define CONFIG_{k} {v}\n' not in config + components:
            raise RuntimeError('Unexpected FFmpeg flag: ' + k)
    files, graph, system = dependencies(tree)
    for path in files.values():
        check_build_paths(path, tree, os.environ['USERPROFILE'])
    out.mkdir(parents=True, exist_ok=False)
    (out / 'bin').mkdir()
    for name, src in files.items():
        shutil.copyfile(src, out / 'bin' / name)
    selected = notices(cache, tree, out, files)
    flags = next(l for l in config.splitlines() if l.startswith('#define FFMPEG_CONFIGURATION '))
    manifest = dict(sources=LOCK['sources'], ffmpeg=flags, packages=selected, dependencies=graph,
                    windows=system, files={n:sha(p) for n,p in sorted(files.items())})
    (out / 'manifest.json').write_text(json.dumps(manifest, indent=2, ensure_ascii=False), encoding='utf-8')
    print('Staged', len(files), 'libraries at', out, flush=True)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--cache', type=Path, default=ROOT / '.work/oss')
    ap.add_argument('--output', type=Path, required=True, help='New directory for libraries, notices and manifest')
    ap.add_argument('--temp', type=Path, help='Parent directory for a fresh, private toolchain')
    ap.add_argument('--jobs', type=int, default=min(12, os.cpu_count() or 4))
    ap.add_argument('--offline', action='store_true')
    args = ap.parse_args()
    if sys.platform != 'win32' or not 1 <= args.jobs <= 64:
        ap.error('Windows x64 and --jobs in 1..64 required')
    if args.output.exists():
        ap.error('Use an empty, new output path')
    cache = args.cache.resolve()
    fetch(cache, args.offline)
    scratch = tempfile.mkdtemp(prefix='ycbuild-', dir=args.temp)
    print('Build workspace (retained for inspection):', scratch, flush=True)
    tree = short_path(scratch)
    prepare(cache, tree)
    ffmpeg(tree, args.jobs)
    mpv(tree, args.jobs)
    stage(cache, tree, args.output.resolve())


if __name__ == '__main__':
    main()
