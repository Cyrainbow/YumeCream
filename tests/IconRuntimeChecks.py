"""Check live window icons and a verification build's real NotifyIcon on an unswitched desktop.

python -B -X utf8 tests/IconRuntimeChecks.py path/to/current-portable --tray
Requires StartupChecks dependencies, Windows and FFmpeg. --tray also uses the
local SDK and restored project cache; it does not capture the Explorer tray.
"""
import argparse
from contextlib import closing
import ctypes as c
from ctypes import wintypes as w
import gc
import hashlib
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import sys
from time import monotonic, sleep
from uuid import uuid4
import xml.etree.ElementTree as ET

import numpy as np
from PIL import Image

sys.dont_write_bytecode = True
import StartupChecks as win

ROOT = Path(__file__).resolve().parents[1]
H = win.H
check = win.checked
send = win.bind(win.user, 'SendMessageTimeoutW', c.c_ssize_t, w.HWND, w.UINT,
                w.WPARAM, w.LPARAM, w.UINT, w.UINT, c.POINTER(c.c_size_t))
load = win.bind(win.user, 'LoadImageW', H, H, w.LPCWSTR, w.UINT, c.c_int, c.c_int, w.UINT)
draw = win.bind(win.user, 'DrawIconEx', w.BOOL, H, c.c_int, c.c_int, H, c.c_int,
                c.c_int, w.UINT, H, w.UINT)
destroy = win.bind(win.user, 'DestroyIcon', w.BOOL, H)
metric = win.bind(win.user, 'GetSystemMetricsForDpi', c.c_int, c.c_int, w.UINT)


class IconInfo(c.Structure):
    _fields_ = [('icon', w.BOOL), ('x', w.DWORD), ('y', w.DWORD), ('mask', H), ('color', H)]


class Bitmap(c.Structure):
    _fields_ = [('kind', w.LONG), ('width', w.LONG), ('height', w.LONG),
                ('pitch', w.LONG), ('planes', w.WORD), ('bpp', w.WORD), ('bits', H)]


icon_info = win.bind(win.user, 'GetIconInfo', w.BOOL, H, c.POINTER(IconInfo))
bitmap_info = win.bind(win.gdi, 'GetObjectW', c.c_int, H, c.c_int, c.POINTER(Bitmap))


def check_native_size(hicon, expected):
    """Do not let DrawIconEx silently rescale a wrong-size window icon."""
    info, data = IconInfo(), Bitmap()
    check(icon_info(hicon, c.byref(info)))
    try:
        check(bitmap_info(info.color, c.sizeof(data), c.byref(data)))
        if data.width != expected or data.height != expected or data.bpp != 32:
            raise RuntimeError(f'Expected {expected}px 32-bit icon, got {data.width}x{data.height} {data.bpp}bit')
    finally:
        win.DeleteObject(info.mask)
        win.DeleteObject(info.color)


def render(hicon, size):
    """Draw the handle directly into a transparent native BGRA bitmap."""
    dc = check(win.CreateDC(None))
    pixels = c.c_void_p()
    desc = win.BitmapInfo(c.sizeof(win.BitmapInfo), size, -size, 1, 32)
    bmp = check(win.CreateDib(dc, c.byref(desc), 0, c.byref(pixels), None, 0))
    old = check(win.Select(dc, bmp))
    try:
        check(draw(dc, 0, 0, hicon, size, size, 0, None, 3))
        data = c.string_at(pixels, size * size * 4)
        return Image.frombytes('RGBA', (size, size), data, 'raw', 'BGRa')
    finally:
        win.Select(dc, old)
        win.DeleteObject(bmp)
        win.DeleteDC(dc)


def compare(name, actual, ico, report):
    size = actual.width
    icon = check(load(None, str(ico), 1, size, size, 0x10))
    try:
        source = render(icon, size)
    finally:
        destroy(icon)
    def premultiplied(image):
        arr = np.asarray(image, dtype=np.float32)
        arr[:, :, :3] *= arr[:, :, 3:] / 255
        return arr
    error = float(np.abs(premultiplied(source) - premultiplied(actual)).mean())
    print(f'{name}  {size}px  mean channel error {error:.3f}', flush=True)
    report[name] = {'px': size, 'mean_channel_error': round(error, 3)}


def window_icons(hwnd, name, out, ico, report):
    dpi = check(win.GetDpi(hwnd))
    for flag, key, label in ((0, 49, 'small'), (1, 11, 'large')):
        value = c.c_size_t()
        check(send(hwnd, 0x7F, flag, 0, 2, 2500, c.byref(value)))  # WM_GETICON
        if not value.value:
            raise RuntimeError(f'No {label} icon returned by {name}')
        expected_size = check(metric(key, dpi))
        check_native_size(value.value, expected_size)
        actual = render(value.value, expected_size)
        path = name + '-' + label
        actual.save(out / (path + '.png'))
        compare(path, actual, ico, report)


def wait_window(process, title):
    result = []
    @win.EnumProc
    def visit(hwnd, _):
        pid = w.DWORD()
        win.GetPid(hwnd, c.byref(pid))
        if process.pid == pid.value and win.IsVisible(hwnd):
            text = c.create_unicode_buffer(256)
            win.GetTitle(hwnd, text, len(text))
            if text.value.startswith(title):
                result.append(hwnd)
        return 1
    deadline = monotonic() + 15
    while monotonic() < deadline and win.Wait(process.handle, 0) != 0:
        win.EnumWindows(visit, 0)
        if result:
            return result[0]
        sleep(.05)
    raise RuntimeError(f'No visible window matching {title}')


def current_release(source, app):
    # Never launch the supplied directory, which may contain a personal profile.
    win.make_copy(source, app)
    version = ET.parse(ROOT / 'src/AnimeDesk.csproj').findtext('./PropertyGroup/Version')
    deps = json.loads((app / 'YumeCream.deps.json').read_text(encoding='utf-8-sig'))
    if not version or f'YumeCream/{version}' not in deps['libraries']:
        raise ValueError(f'Use the current YumeCream {version} portable build')
    if not all((app / name).is_file() for name in ('YumeCream.dll', 'libmpv-2.dll', 'portable.flag')):
        raise ValueError('The isolated copy is missing application files or the playback core')


def offline_profile(app, theme):
    win.write_test_preferences(app, argparse.Namespace(theme=theme, startup_page='首页', maximized=False))
    # StartupChecks' SQLite connection can outlive its completed transaction.
    gc.collect()


def seed(app, output):
    clip = output / 'sample.mp4'
    subprocess.run(['ffmpeg.exe', '-nostdin', '-v', 'error', '-f', 'lavfi', '-i',
                    'color=#384654:size=640x360:rate=8:duration=30', '-c:v', 'libx264',
                    '-preset', 'ultrafast', str(clip)], check=True)
    # MediaContent.Sample hashes the entire stream for a small clip. Fail if
    # the fixture ever outgrows that case instead of bypassing resume guards.
    info = clip.stat()
    if not 0 < info.st_size <= 3 * 65536:
        raise ValueError('Unexpected synthetic MP4 size for a whole-file fingerprint')
    digest = hashlib.sha256(clip.read_bytes()).hexdigest().upper()
    item = dict(Id='clip', Path=str(clip), UpdatedUtc='2026-04-01T12:00:00Z', Position=8, Duration=30,
                Fingerprint=f'{info.st_size}-{digest}', Size=info.st_size,
                ModifiedTicks=621355968000000000 + info.st_mtime_ns // 100)
    season = dict(Id='season', Name='图标测试', Series='图标测试',
                  Episodes=[dict(Id='ep', Number=1, Files=[item])])
    with closing(sqlite3.connect(app / 'Data/library.sqlite3')) as db, db:
        header = json.loads(db.execute("SELECT payload FROM records WHERE kind='library'").fetchone()[0])
        header['Prefs']['Resume'] = True
        db.execute("UPDATE records SET payload=? WHERE kind='library'", (json.dumps(header),))
        db.execute("INSERT INTO records VALUES ('season','season',?)", (json.dumps(season),))


def build_tray(out, theme):
    sdk, cache = ROOT / '.tools/dotnet/dotnet.exe', ROOT / '.work/packages'
    dest = out / 'verification'
    subprocess.run(['pwsh', '-NoProfile', '-File', ROOT / 'tests/CopyTestSources.ps1',
                    '-Root', ROOT, '-Work', dest], check=True)
    (dest / 'tests').mkdir()
    shutil.copyfile(Path(__file__).with_suffix('.cs'), dest / 'tests/ShellVerify.cs')
    os.environ.update(DOTNET_CLI_HOME=str(dest / 'home'), DOTNET_ROOT=str(sdk.parent),
                      DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true', DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',
                      NUGET_PACKAGES=str(cache), DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
                      DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_NOLOGO='1', ANIME_TEST_ROOT=str(dest / 'app/Data'))
    subprocess.run([sdk, 'build', dest / 'src/AnimeDesk.csproj', '-c', 'Release', '--disable-build-servers',
                    '-o', dest / 'app', '--source', cache, '-p:Verification=true',
                    '-p:RestoreLockedMode=true', '-p:NuGetAudit=false'], check=True)
    (dest / 'app/portable.flag').touch()
    offline_profile(dest / 'app', theme)
    return dest / 'app'


def run(app, out, ico, report, tray=False, empty=False):
    name = 'YumeCreamIcons' + uuid4().hex
    old = check(win.GetThreadDesktop(win.GetThreadId()))
    desk = check(win.CreateDesktop(name, None, None, 0, 0x00ff, None))
    proc, si = win.Process(), win.Startup()
    try:
        check(win.SetDesktop(desk))
        win.SetDpi(H(-4))
        si.size, si.desktop = c.sizeof(si), name
        exe = str(app / 'YumeCream.exe')
        args = c.create_unicode_buffer(subprocess.list2cmdline([exe, '--verify'])) if tray else None
        check(win.CreateProc(exe, args, None, None, False, 0, None, str(app), c.byref(si), c.byref(proc)))
        if empty:
            main = wait_window(proc, 'YumeCream')
            sleep(1)
            window_icons(main, 'empty', out, ico, report)
            win.shot(main, 2)[0].save(out / 'empty-library.png')
            check(win.PostMessage(main, 0x10, 0, 0))
        elif not tray:
            player = wait_window(proc, '图标测试')
            overlay = wait_window(proc, '播放控制')
            sleep(.9)
            window_icons(player, 'player', out, ico, report)
            window_icons(overlay, 'overlay', out, ico, report)
            win.shot(overlay, 2)[0].save(out / 'controls-layer.png')
            check(win.PostMessage(player, 0x10, 0, 0))
            main = wait_window(proc, 'YumeCream')
            sleep(.8)
            window_icons(main, 'main', out, ico, report)
            win.shot(main, 2)[0].save(out / 'main-window.png')
            check(win.PostMessage(main, 0x10, 0, 0))
        if win.Wait(proc.handle, 12000):
            raise TimeoutError('Isolated instance did not close')
        code = w.DWORD()
        check(win.GetExitCode(proc.handle, c.byref(code)))
        if code.value:
            raise RuntimeError(f'Isolated instance failed with code {code.value}')
        if tray:
            shutil.copyfile(app / 'Data/notify-instance.png', out / 'notify-instance.png')
            with Image.open(out / 'notify-instance.png') as actual:
                compare('notify-instance', actual, ico, report)
    finally:
        if proc.handle:
            if win.Wait(proc.handle, 3000):
                win.Terminate(proc.handle, 3)
                win.Wait(proc.handle, 3000)
            win.CloseHandle(proc.thread)
            win.CloseHandle(proc.handle)
        win.SetDesktop(old)
        win.CloseDesktop(desk)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('app', type=Path)
    parser.add_argument('--output', type=Path, default=ROOT / '.work/icon-runtime')
    parser.add_argument('--ico', type=Path, default=ROOT / 'src/Art/YumeCream.ico')
    parser.add_argument('--tray', action='store_true')
    parser.add_argument('--theme', default='浅灰', choices=['浅灰', '深灰'])
    args = parser.parse_args()
    parent = args.output.resolve()
    out = parent / ('icons-' + uuid4().hex)
    out.mkdir(parents=True)
    app = out / 'portable'
    app.mkdir()
    print('Evidence directory:', out, flush=True)
    os.environ.update(TMP=str(out), TEMP=str(out))
    sdk = ROOT / '.tools/dotnet'
    if (sdk / 'dotnet.exe').is_file():
        os.environ.update(DOTNET_ROOT=str(sdk), DOTNET_ROOT_X64=str(sdk))
    report = {}
    ico = args.ico.resolve(strict=True)
    try:
        current_release(args.app.resolve(strict=True), app)
        offline_profile(app, args.theme)
        run(app, out, ico, report, empty=True)
        seed(app, out)
        run(app, out, ico, report)
        if args.tray:
            run(build_tray(out, args.theme), out, ico, report, tray=True)
    finally:
        # Only the two just-created disposable build trees can be removed.
        # Keep all captures, diagnostics and the synthetic test clip.
        for folder in (app, out / 'verification'):
            if (folder.exists() and out.resolve().parent == parent and
                    folder.resolve() == folder and folder.parent == out):
                shutil.rmtree(folder)
    (out / 'icons.json').write_text(json.dumps(report, indent=2), encoding='utf-8')
    if any(test['mean_channel_error'] > 2 for test in report.values()):
        raise RuntimeError('Window / NotifyIcon artwork differs from the multi-size ICO')
    print('PASS live icons')
