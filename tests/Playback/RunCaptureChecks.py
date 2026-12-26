"""Run the real WPF player with a silent numbered fixture on an unswitched desktop.

From the repository root, run python -X utf8 tests/Playback/RunCaptureChecks.py.
Requires the project SDK, local package cache, FFmpeg with drawtext, and the
Python dependencies of tests/StartupChecks.py. No user profile is loaded.
"""
import argparse
import ctypes as c
from ctypes import wintypes as w
import os
from pathlib import Path
import shutil
import subprocess
import sys
from uuid import uuid4

sys.dont_write_bytecode = True
HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE.parent))
import StartupChecks as desktop


def run_isolated(executable, output, *media_args):
    name = "YumeCreamCapture" + uuid4().hex
    station = desktop.checked(desktop.CreateDesktop(name, None, None, 0, 0x00FF, None))
    try:
        info = desktop.Startup()
        info.size = c.sizeof(info)
        info.desktop = name
        proc = desktop.Process()
        args = c.create_unicode_buffer(subprocess.list2cmdline([executable, *media_args, output]))
        desktop.checked(desktop.CreateProc(str(executable), args, None, None, False, 0x08000000,
                                           None, str(output), c.byref(info), c.byref(proc)))
        try:
            if desktop.Wait(proc.handle, 90000) != 0:
                desktop.Terminate(proc.handle, 3)
                raise TimeoutError("Test player stalled")
            status = w.DWORD()
            desktop.checked(desktop.GetExitCode(proc.handle, c.byref(status)))
        finally:
            desktop.CloseHandle(proc.thread)
            desktop.CloseHandle(proc.handle)
    finally:
        desktop.CloseDesktop(station)
    return status.value


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=ROOT / ".work" / "capture")
    parser.add_argument("--fixture", type=Path, help="Previously generated folder from samples.ps1 -Capture")
    args = parser.parse_args()
    output = args.output.resolve() / ("check-" + uuid4().hex)
    output.mkdir(parents=True)
    print(f"Test directory: {output}", flush=True)
    sdk = ROOT / ".tools" / "dotnet" / "dotnet.exe"
    if not sdk.is_file():
        sdk = Path(shutil.which("dotnet.exe") or "dotnet.exe").resolve(strict=True)
    packages = ROOT / ".work" / "packages"
    os.environ.update(DOTNET_ROOT=str(sdk.parent), DOTNET_CLI_HOME=str(output / "home"),
                      DOTNET_GENERATE_ASPNET_CERTIFICATE="false", DOTNET_CLI_TELEMETRY_OPTOUT="1",
                      DOTNET_NOLOGO="1", NUGET_PACKAGES=str(packages), TEMP=str(output), TMP=str(output))
    media = args.fixture
    if media is None:
        folder = subprocess.check_output(["pwsh.exe", "-NoProfile", "-File", HERE / "samples.ps1",
                                          "-Capture", "-OutputDir", output], encoding="utf-8")
        media = Path(folder.strip())
    media = media.resolve(strict=True)
    subprocess.run([sdk, "build", HERE / "PlaybackChecks.csproj", "-c", "Release",
                    "--source", packages, "-p:NuGetAudit=false", "--disable-build-servers",
                    "--artifacts-path", output / "build", "-o", output / "bin"], check=True)
    status = run_isolated(output / "bin" / "PlaybackChecks.exe", output, "--capture", media)
    log = next(output.glob("capture-*/verify.txt"), None)
    result = log.read_text(encoding="utf-8") if log else "No test log produced"
    print(result)
    if status or not result.rstrip().endswith("PASS CAPTURE"):
        raise RuntimeError(f"Player checks failed ({status})")


if __name__ == "__main__":
    main()
