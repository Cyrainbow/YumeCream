"""Assemble a pinned Windows core source ZIP without executing any upstream code."""
import argparse
import hashlib
import json
import re
import shutil
import subprocess
import tarfile
import tempfile
import zipfile
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path


HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
WORK = ROOT / '.work/yc-release-deps'
PREFIX = 'mingw-w64-ucrt-x86_64-'
BASE_URL = 'https://repo.msys2.org/mingw/sources/'

# SHA-256 of the original MSYS2 *source* archives. lock.json pins the binaries.
# Recheck these archives and the supplementary notices when updating the core.
SOURCE_HASHES = {
    'brotli-1.2.1-2': '44b8240951571f703c4429b4742374dc4eb389f94351cc223efa8edd56deb304',
    'bzip2-1.0.8-4': 'fd9360917314d1cbccb3cb15ed8450d1e56b8a9f733b606504aba52c52159e54',
    'crt-14.0.0.r777.g38da246f8-2': '21652f591b9a7230b89ff0635c86eb0c9fabb90fef31527325ccea2f357b5566',
    'dav1d-1.5.5-1': '6d1b95af045758d4266ed0accd97a1822b12dd98ed9df1fb5ae19f07c0fb18e5',
    'expat-2.11.0-1': 'afc302f73fc25cde665ba49ab43f266d7943a86f57016bb7ac52e42548aca8ec',
    'fast_float-8.3.2-1': '76b6ab85fdf2891c0f6f30edf294a87504b79e719dca5cbd115ea3ac960bc15e',
    'fontconfig-2.18.4-1': '7168fb268671f92ab62864302aaec737c93dbeff514509c31dbff38a717745b6',
    'freetype-2.15.0-1': '2f09c60b72bd249642d055aa5a34edf2577392e592415f3f4730dd37990b47ad',
    'fribidi-1.0.18-1': '7cd0b6290516a7d61b1508d79c18d2661170a0e3189582ded99bd9879cc159b2',
    'gcc-16.2.0-7': 'bdd1b2cd820cd67d38b42a174180bdd589b80b97af1a8b042d6c4da9176bac93',
    'gcc-16.2.0-9': '6792c1ac9ce1eced76344571f495713f02beb0df87a8eed50e779fdcfd4f211f',
    'gettext-1.0-1': 'cca0d0c8f60353faccc5ad40405240014e4a7ccc8b1c6ca9f4626aef3097d26e',
    'glib2-2.90.3-2': 'd9883f22598ed0732ab05ee57dc9600fc70e191c69dce3ff0b7e96bb5ad35539',
    'glslang-16.7.0-1': '4cb0713403415d3ea667ca663ab011c1efd50442eeff56d79a1e5aed42268e0d',
    'graphite2-1.3.15-1': 'eb76ce274c68ea6bad0883144c21e44a803ec94fed9dc0f6584feb0a8415a1d6',
    'harfbuzz-15.2.0-3': '2b9f832b14ac4d5343b7bb10a8d5149e8c6f54af3b7c84dfbdab30852a7468c7',
    'headers-14.0.0.r777.g38da246f8-2': '3808ed566c0e73b7958ceab07e540d28395c512bbf8d295ea1b25b7ce93e2331',
    'lcms2-2.20-1': 'bd64f180388f8389be37b6c1191b8f8d4d624affed963fc453c0fe2a3700d942',
    'libass-0.17.5-1': '4a68edae2c1454ffcf7cf0a6fccf6930c876caa5fe2422cdb0b34d1fc0f5fb03',
    'libdovi-3.5.0-1': 'cd5effd5d11e635f7e557e56606c0d7de5028cda7acbdd80445ea294d5343c5e',
    'libiconv-1.19.1-1': 'ed46bb1b524ad9bd9d843091bf7b18ab23e5cd21fef6de743c8c943bdc11dabe',
    'libplacebo-7.387.0-1': '524698cf028391134e1ce199fe47ebbefb4e26b2d4cb68273365448103031942',
    'libpng-1.6.59-2': '7f7c029d119427fe7b36be8a79228f831062bedadee1f49c9e0919fe6d7a459a',
    'libunibreak-7.0-1': '3d51ed18b20deb475c6947ea8fdabb7d6107962e2e6e690de90e5227537728ad',
    'pcre2-10.50-2': 'b0f7d8e35e348dae41eca74ac31b98cf68eac55393c594ed1cd812710d57d9cc',
    'python-glad-2.0.8-3': '98be4ed02dca83b0fec6e80db14441a37bdbfb0d47895f596cc841fffe7e567f',
    'rust-1.101.0-1': '7655f5c36cc132ce86c68b94379f6bfd1563aaeb2fe734652e2f48cb2a79ea41',
    'shaderc-2026.5-1': '7770057cc1e661530b2dc3be1ba70c154c80cfcac882f97b29a4a86dffd032e9',
    'spirv-cross-1~1.4.370.0-1': '7c1f460768dbb3adc9ad714e753ca3939fca4d3c53a44e30767a7c65a0d1f7c8',
    'spirv-headers-2~1.4.363.0-1': '261200e7faf30b0cdfd8a6987543c3ab62710e8eb29d727313518d3e7c363f07',
    'spirv-headers-2~1.4.370.0-1': 'c8f8087435e293fcdaf07219b7f51bb92112916c274cf346d178fbd38d7a6fe5',
    'spirv-tools-3~1.4.363.0-1': '6110f9257bd8d63da9b8d981c1093fd28f99a7d51c34f067c3a1c5db5e46454a',
    'spirv-tools-3~1.4.370.0-1': '3077f8a82e78ff3930175fb7286c6dd5635406b3be0e9d98317ec63e388415ef',
    'vulkan-headers-1~1.4.363.0-1': '8becfcd6d5ec4a744adfcac7c12f6363e45a48abe3af75003baacf344e8caaa6',
    'vulkan-headers-1~1.4.370.0-1': '9007d4bda525e7516f3b5206807e78bfdac0dd00c98b5b1cd16fb9eae6d18c87',
    'vulkan-loader-1~1.4.370.0-1': '2fa4bca860e9bad9dfa243f07ccdfb7936eee370f9543be5e83af48e2914fa5b',
    'winpthreads-14.0.0.r777.g38da246f8-2': '7d9ae822487749732b49471da08490e239f3d690ff23faf6e18fe4faa5913c7a',
    'xxhash-0.8.4-1': 'a5dee4a8182393215c25b8d8458c4592a5e69e21e774d5dfee09617a6ff1c0cc',
    'zlib-1.4-3': 'eb1622b2b3d51f1f9e9ad763a681338730a2a2b8c1adafdd4f3a5bd5388dca65',
}

# Selected static libraries, headers and generators in the respective BUILDINFOs.
RELATED = {
    'libdovi': ('rust',),
    'shaderc': ('gcc', 'glslang', 'spirv-tools', 'spirv-headers'),
    'glslang': ('spirv-tools',),
    'spirv-tools': ('spirv-headers',),
    'libplacebo': ('xxhash', 'fast_float', 'python-glad', 'vulkan-headers'),
    'vulkan-loader': ('vulkan-headers',),
}
RUST_NOTICE = 'notices/libdovi-RUST-NOTICES.txt'


def check(value, message):
    if not value:
        raise ValueError(message)


def sha(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def fetch(path, url, digest, offline):
    if path.exists() and sha(path) == digest:
        return
    check(not offline, f'Missing or corrupt offline source: {path.name}')
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as tmp:
        part = Path(tmp.name)
    try:
        subprocess.run(['curl.exe', '--disable', '-fsS', '--proto', '=https', '--retry', '2',
                        '--connect-timeout', '15', '--max-time', '300', '--max-filesize', '350000000',
                        '-o', str(part), url], check=True)
        check(sha(part) == digest, f'Source checksum mismatch: {path.name}')
        part.replace(path)
    finally:
        part.unlink(missing_ok=True)


def members(path):
    import zstandard
    with path.open('rb') as src, zstandard.ZstdDecompressor().stream_reader(src) as stream:
        with tarfile.open(fileobj=stream, mode='r|') as archive:
            for item in archive:
                if item.isfile():
                    yield item.name, archive.extractfile(item)


def values(text, key):
    return re.findall(r'^\s*' + key + r' = (.+)$', text, re.M)


def binary_info(pkg, args, files):
    path = args.archives / pkg['file']
    check(sha(path) == pkg['sha256'], f'Binary package checksum mismatch: {path.name}')
    info, found = '', set()
    for name, stream in members(path):
        if name == '.BUILDINFO':
            info = stream.read().decode()
        dll = name.rsplit('/', 1)[-1].lower()
        if name.startswith('ucrt64/bin/') and dll in pkg['dlls']:
            check(hashlib.file_digest(stream, 'sha256').hexdigest() == files[dll], f'Wrong DLL: {dll}')
            found.add(dll)
    check(found == set(pkg['dlls']), f'Unaccounted DLLs: {path.name}')
    for key, field in [('pkgbase', 'base'), ('pkgname', 'name'), ('pkgver', 'version')]:
        check(values(info, key) == [pkg[field]], f'Wrong {key}: {path.name}')
    return info


def inspect_source(path, key, records):
    digests = {}
    for name, stream in members(path):
        if name.count('/') != 1:  # VCS mirror internals are covered by the outer file hash.
            continue
        leaf = name.split('/')[1]
        if leaf == '.SRCINFO':
            data = stream.read()
            info = data.decode()
            digests[leaf] = hashlib.sha256(data).hexdigest()
        else:
            digests[leaf] = hashlib.file_digest(stream, 'sha256').hexdigest()
    base = values(info, 'pkgbase')[0].removeprefix('mingw-w64-')
    epoch = ''.join(v + '~' for v in values(info, 'epoch'))
    version = epoch + values(info, 'pkgver')[0] + '-' + values(info, 'pkgrel')[0]
    check(f'{base}-{version}' == key, f'SRCINFO version mismatch: {key}')
    for pkg in records:
        check(digests['PKGBUILD'] == pkg['pkgbuild_sha256sum'], f'PKGBUILD mismatch: {key}')
    upstream = []
    for ref, digest in zip(values(info, 'source'), values(info, 'sha256sums'), strict=True):
        alias, _, url = ref.rpartition('::')
        if not url.startswith('git+'):
            measured = digests[alias or url.rsplit('/', 1)[-1]]
            check(digest in ('SKIP', measured), f'Bad recipe input: {ref}')
        if '://' in url:
            upstream.append({'source': url, 'recipe_sha256': digest})
    check(upstream, f'No upstream source in {key}')
    return dict(upstream=upstream, top_level_sha256=digests)


def crate_sources():
    crates = {}
    notice = (HERE / RUST_NOTICE).read_text('utf8')
    for url, digest in re.findall(r'(https://static\.crates\.io/crates/[\w-]+/[\w.+-]+\.crate)\s+SHA256: ([0-9a-f]{64})', notice):
        file = url.rsplit('/', 1)[1]
        crates[file] = dict(path='crates/' + file, url=url, sha256=digest)
    check(len(crates) == 38, 'Review libdovi Rust sources')
    return crates


def verify_index(path, version):
    # The release check separately hashes every member. Bind the listed digests to
    # the reviewed project inputs rather than accepting an archive's own claims.
    with zipfile.ZipFile(path) as archive:
        for name in ('sources.json', 'README.txt'):
            check(archive.getinfo(name).file_size <= 2_000_000, f'Unexpected index size: {name}')
        index = json.loads(archive.read('sources.json'))
        check(index['version'] == version, 'Incorrect version')
        check(archive.read('README.txt') == README.format(version=version).encode(), 'Unexpected instructions')
    check(index['sources'] == json.loads((HERE / 'lock.json').read_text('utf8'))['sources'], 'Wrong source revisions')
    check(index['rust'] == crate_sources(), 'Unexpected Rust sources')
    check(index['msys2'].keys() == SOURCE_HASHES.keys(), 'Unexpected MSYS2 source inventory')
    for key, digest in SOURCE_HASHES.items():
        item = index['msys2'][key]
        file = f'mingw-w64-{key}.src.tar.zst'
        check(item['path'] == 'msys2/' + file and item['url'] == BASE_URL + file and item['sha256'] == digest,
              f'Unverified archived source: {key}')
    print(f'PASS pinned upstream archives, {len(SOURCE_HASHES)} MSYS2 sources and {len(index["rust"])} Rust crates')


def collect(args):
    manifest = args.build / 'core/manifest.json'
    data = json.loads(manifest.read_text('utf8'))
    lock = json.loads((HERE / 'lock.json').read_text('utf8'))
    check(data['sources'] == lock['sources'], 'Source revisions differ from lock.json')
    paths = {'manifest.json': manifest}
    for name in ('core.py', 'ffmpeg.sh', 'lock.json', 'Sources.py', RUST_NOTICE,
                 'notices/libass-0.17.5-COPYING.txt', 'notices/libplacebo-shaderc-NOTICES.txt'):
        paths['build/native/' + name] = HERE / name
    for name, item in lock['sources'].items():
        path = args.build / 'sources' / (name + '.tar.gz')
        check(sha(path) == item['sha256'], f'Wrong source: {path.name}')
        paths['sources/' + path.name] = path

    packages = {p['name']: p for p in lock['packages']}
    matched, related = defaultdict(list), defaultdict(list)
    for pkg in data['packages']:
        pinned = packages[pkg['name']]
        check(all(pkg[k] == v for k, v in pinned.items()), f"Manifest differs: {pkg['name']}")
        info = binary_info(pkg, args, data['files'])
        key = pkg['base'].removeprefix('mingw-w64-') + '-' + pkg['version']
        check(pkg['recipe'] == BASE_URL + f'mingw-w64-{key}.src.tar.zst', f'Wrong recipe URL: {key}')
        matched[key].append(dict(package=pkg['name'], pkgbuild_sha256sum=values(info, 'pkgbuild_sha256sum')[0]))
        for dep in RELATED.get(pkg['name'].removeprefix(PREFIX), ()):
            [installed] = [s for s in values(info, 'installed') if re.match(re.escape(PREFIX + dep + '-') + r'\d', s)]
            related[installed.removeprefix(PREFIX).removesuffix('-any')].append(pkg['name'])
    check(matched.keys() | related.keys() == SOURCE_HASHES.keys(), 'Review MSYS2 source pins')

    recipes = {}
    for key, digest in SOURCE_HASHES.items():
        file = f'mingw-w64-{key}.src.tar.zst'
        recipes[key] = dict(path='msys2/' + file, url=BASE_URL + file, sha256=digest,
                            verified_buildinfo=matched.get(key, []), installed_for=related.get(key, []))
    crates = crate_sources()
    with ThreadPoolExecutor(6) as pool:
        jobs = []
        for item in [*recipes.values(), *crates.values()]:
            path = args.cache / Path(item['path']).name
            paths[item['path']] = path
            jobs.append(pool.submit(fetch, path, item['url'], item['sha256'], args.offline))
        for job in jobs:
            job.result()
    for key, item in recipes.items():
        item.update(inspect_source(paths[item['path']], key, item['verified_buildinfo']))
    index = dict(version=args.version, sources=data['sources'], msys2=recipes, rust=crates)
    print(f'{len(data["packages"])} package records matched {len(matched)} recipes, '
          f'{len(recipes)-len(matched)} supplemental recipes, {len(crates)} Rust crates.')
    return paths, index


README = """YumeCream {version} Windows x64 播放内核源码材料

核对方式
  SHA256SUMS.txt 列出除自身外每个文件的 SHA-256。manifest.json 记录编译配置、
  DLL 哈希、导入关系、原始二进制包名称与哈希。sources.json 补充官方来源、版本及哈希。
  sources/ 下是 FFmpeg、mpv 和 Meson 的原始上游归档，按 build/native/lock.json 核验。
  msys2/ 下是 MSYS2 原始 .src.tar.zst 包，内含 PKGBUILD、.SRCINFO、源码和相应补丁。
  verified_buildinfo 记录由锁定二进制包 .BUILDINFO 核对的 PKGBUILD 哈希。
  installed_for 仅表明该版本出现在指明软件包的构建环境中，不能证明最终链接了哪些代码。
  shaderc 构建记录所列 SPIRV-Tools 1.4.363.0 和本地工具链的 1.4.370.0 均有保留。
  shaderc 构建环境的 GCC 16.2.0-7 与随包动态库对应的 16.2.0-9 分别归档。
  libdovi 构建环境的 Rust 1.101.0-1 源包含标准库、上游许可、构建配置和 MSYS2 补丁。
  附加源包只核对 .BUILDINFO 所列版本、源包哈希和配方元数据，未独立比对其二进制。
  top_level_sha256 为源包顶层文件的实测哈希。普通输入已与 .SRCINFO 哈希比对。
  SKIP 表示上游未提供文件哈希。未做签名验证，未另行重算 Git 仓库快照的配方哈希。
  crates/ 对应 build/native/notices/libdovi-RUST-NOTICES.txt 所列 Rust 依赖和哈希。

使用方式
  解压到 Windows x64 工作目录。使用 Python 3.12、zstandard、pefile 和 curl.exe。
  从解压根目录执行以下命令，使用随附的三份上游归档自编 FFmpeg 和 libmpv。
  python -B build/native/core.py --cache sources --output rebuilt-core
  此命令会联网获取 lock.json 锁定的 MSYS2 工具链和运行库二进制包。若已将对应包
  放入 sources/archives/，可追加 --offline。输出目录须尚不存在。
  单独重编 MSYS2 组件需另建相应版本的 MSYS2 UCRT64 环境，解开对应源包，检查
  PKGBUILD、.SRCINFO 及依赖后按该包的构建说明操作。打包脚本没有执行上游配方。

范围
  这是候选版本的工程材料。没有收录应用程序、独立的 MiSans 字体、安装程序、
  .NET 运行时、Windows 系统组件或 MSYS2 二进制包。上游原始归档保留项目自带的
  资源和测试文件。应用及打包脚本请参阅同版本项目源码。
  未完整追溯全部静态链接、传递依赖、动态加载组件、Rust 标准库、开发和测试依赖，
  也未证明可逐字节重建所有组件。发布前仍须复查对应源码覆盖和许可义务。
"""


def write_zip(output, paths, index):
    metadata = {
        'sources.json': json.dumps(index, ensure_ascii=False, indent=2).encode(),
        'README.txt': README.format(version=index['version']).encode(),
    }
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=output.parent, delete=False) as tmp:
        part = Path(tmp.name)
    try:
        sums = {}
        with zipfile.ZipFile(part, 'w') as archive:
            for name, path in sorted(paths.items()):
                sums[name] = sha(path)
                with path.open('rb') as src, archive.open(zipfile.ZipInfo(name), 'w') as dest:
                    shutil.copyfileobj(src, dest, 1024 * 1024)
            for name, data in metadata.items():
                sums[name] = hashlib.sha256(data).hexdigest()
                archive.writestr(zipfile.ZipInfo(name), data)
            lines = ''.join(f'{digest}  {name}\n' for name, digest in sorted(sums.items()))
            archive.writestr(zipfile.ZipInfo('SHA256SUMS.txt'), lines)
        check(part.stat().st_size < 1_000_000_000, 'Split the source bundle before release')
        with zipfile.ZipFile(part) as archive:
            for name, digest in sums.items():
                with archive.open(name) as stream:
                    check(hashlib.file_digest(stream, 'sha256').hexdigest() == digest, f'Bad ZIP member: {name}')
            check(archive.read('SHA256SUMS.txt') == lines.encode(), 'Bad ZIP checksums')
        part.replace(output)
    finally:
        part.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument('--verify-index', type=Path, help='Check the ZIP inventory against project pins')
    source.add_argument('--build', type=Path, help='Contains core/manifest.json and sources/')
    parser.add_argument('--version', required=True)
    parser.add_argument('--archives', type=Path, default=ROOT / '.work/oss/archives')
    parser.add_argument('--cache', type=Path, default=WORK / 'cache')
    parser.add_argument('--output', type=Path, default=WORK, help='ZIP file or destination directory')
    parser.add_argument('--offline', action='store_true')
    args = parser.parse_args()
    if not re.fullmatch(r'[0-9]+(?:\.[0-9]+){2}(?:-[\w.-]+)?', args.version):
        parser.error('Expected a release version such as 1.2.3')
    if args.verify_index:
        verify_index(args.verify_index, args.version)
        return
    output = args.output
    if output.is_dir() or output.suffix.lower() != '.zip':
        output /= f'YumeCream-{args.version}-CoreSources.zip'
    paths, index = collect(args)
    write_zip(output, paths, index)
    print(f'{sha(output)}  {output} ({output.stat().st_size} bytes)')


if __name__ == '__main__':
    main()
