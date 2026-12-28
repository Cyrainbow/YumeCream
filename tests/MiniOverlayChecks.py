"""Render the mini player on an unswitched Windows desktop. Requires the startup test dependencies."""
import argparse
import ctypes as c
import os
from pathlib import Path
import shutil
import subprocess
from uuid import uuid4

import StartupChecks as desk

ROOT = Path(__file__).resolve().parents[1]


def launch(exe, case):
    name = "MiniFont" + uuid4().hex
    desktop = desk.checked(desk.CreateDesktop(name, None, None, 0, 0x00FF, None))
    try:
        si, proc = desk.Startup(), desk.Process()
        si.size, si.desktop = c.sizeof(si), name
        cmd = c.create_unicode_buffer(subprocess.list2cmdline([str(exe), case]))
        desk.checked(desk.CreateProc(str(exe), cmd, None, None, False, 0x08000000,
                                     None, str(exe.parent), c.byref(si), c.byref(proc)))
        try:
            if desk.Wait(proc.handle, 60000):
                desk.Terminate(proc.handle, 1)
                raise TimeoutError(case)
            code = c.c_ulong()
            desk.checked(desk.GetExitCode(proc.handle, c.byref(code)))
            result = (exe.parent / case / 'verify.txt').read_text('utf-8')
            print(result)
            if code.value or not result.rstrip().endswith('PASS independent overlay'):
                raise RuntimeError(case)
        finally:
            desk.CloseHandle(proc.thread)
            desk.CloseHandle(proc.handle)
    finally:
        desk.CloseDesktop(desktop)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--verified-fixture', type=Path, help="Existing 4.009 directory from an isolated MiSans verification build")
    args = parser.parse_args()
    work = ROOT / '.work' / ('mini-overlay-' + uuid4().hex)
    work.mkdir(parents=True)
    print('Evidence:', work, flush=True)
    sdk = ROOT / '.tools/dotnet/dotnet.exe'
    if not sdk.exists():
        sdk = Path(shutil.which('dotnet.exe'))
    os.environ.update(DOTNET_ROOT=str(sdk.parent), DOTNET_ROOT_X64=str(sdk.parent),
                      DOTNET_GENERATE_ASPNET_CERTIFICATE='false', DOTNET_CLI_TELEMETRY_OPTOUT='1')
    subprocess.run(['pwsh', '-NoProfile', '-File', str(ROOT / 'tests/CopyTestSources.ps1'),
                    '-Root', str(ROOT), '-Work', str(work), '-IncludeMini'], check=True)
    for source in ('MiniOverlayChecks.cs', 'GlyphAudit.cs'):
        shutil.copyfile(ROOT / 'tests' / source, work / 'mini' / source)
    out = work / 'overlay'
    subprocess.run([sdk, 'build', work / 'mini/YumeCream.Mini.csproj', '-c', 'Release',
                    '-p:Verification=true', '-p:StartupObject=YumeCream.Mini.MiniWindow',
                    '-p:NuGetAudit=false', '--source', work, '-o', out], check=True)
    exe = out / 'YumeCream.Mini.exe'
    if not args.verified_fixture:
        launch(exe, 'fallback')
        return
    source = args.verified_fixture.resolve(strict=True)
    if (not source.is_relative_to(ROOT / '.work') or
            source.parts[-4:] != ('verification-local', 'YumeCream', 'LocalFonts', '4.009')):
        raise ValueError('Use only a verification-local fixture under .work')
    target = out / 'verification-local/YumeCream/LocalFonts/4.009'
    target.mkdir(parents=True)
    for name in ('YumeCream.active', 'MiSans-Agreement.pdf', 'MiSans-Regular.ttf',
                 'MiSans-Demibold.ttf', 'MiSans-Semibold.ttf'):
        file = source / name
        if file.is_symlink() or not file.is_file() or file.stat().st_size > 9_000_000:
            raise ValueError(name)
        shutil.copyfile(file, target / name)
    # Existing local files must not override the host's choice. Then verify
    # revalidation and rejection without editing the original fixture.
    launch(exe, 'fallback')
    launch(exe, 'optional')
    (target / 'MiSans-Regular.ttf').write_bytes(b'invalid')
    launch(exe, 'rejected')


if __name__ == '__main__':
    main()
