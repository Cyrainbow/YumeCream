"""Measure navigation in a disposable portable copy on an unswitched Win32 desktop."""

import argparse
from contextlib import closing
import ctypes as c
from ctypes import wintypes as w
import hashlib
import importlib.util
import json
from pathlib import Path
import shutil
import sqlite3
from statistics import median
import sys
from threading import Event, Thread
from time import perf_counter, sleep
from uuid import uuid4

sys.dont_write_bytecode = True
import numpy as np

BASE = Path(__file__).resolve().parents[1] / ".work" / "navigation"
spec = importlib.util.spec_from_file_location("private_desktop", BASE.parents[1] / "tests" / "StartupChecks.py")
desktop = importlib.util.module_from_spec(spec)
spec.loader.exec_module(desktop)

SetWindowPos = desktop.bind(desktop.user, "SetWindowPos", w.BOOL, w.HWND, w.HWND, c.c_int, c.c_int, c.c_int, c.c_int, w.UINT)
ScreenToClient = desktop.bind(desktop.user, "ScreenToClient", w.BOOL, w.HWND, c.POINTER(w.POINT))
IsReparsePoint = 0x400
LOCALIZATIONS = "cs de es fr it ja ko pl pt-BR ru tr zh-Hans zh-Hant".split()
RAIL = [
    ("首页", "从第一部番剧开始"),
    ("番剧库", "番剧库"),
    ("收藏", "收藏"),
    ("发现", "发现"),
    ("历史", "观看历史"),
    ("统计", "个人统计"),
    ("设置", "设置"),
]
SETTINGS = [
    ("常规", "启动与退出"),
    ("外观与首页", "窗口外观"),
    ("媒体库", "视频文件夹"),
    ("播放与字幕", "内置播放器"),
    ("网络与资料", "连接方式"),
    ("数据与备份", "备份与恢复"),
    ("关于", None),
]


def plain(path, directory=False):
    if path.is_symlink():
        return False
    try:
        attrs = path.lstat().st_file_attributes
    except FileNotFoundError:
        return False
    return not attrs & IsReparsePoint and (path.is_dir() if directory else path.is_file())


def make_copy(source, app):
    configs = {"YumeCream.deps.json", "YumeCream.runtimeconfig.json"}
    for name in configs:
        if not plain(source / name):
            raise ValueError(f"Missing ordinary published application configuration {name}")
    manifest = json.loads((source / "YumeCream.deps.json").read_text(encoding="utf-8-sig"))
    target = manifest["runtimeTarget"]["name"]
    if not target.endswith("/win-x64"):
        raise ValueError(f"Expected a win-x64 publication, got {target}")
    core_manifest = source / "licenses/native-manifest.json"
    pins = json.loads((Path(__file__).resolve().parents[1] / "build/native/payload.json").read_text(encoding="utf-8"))
    native = set(pins["compiled"]) | set(pins["runtime"])
    if plain(core_manifest):
        core = json.loads(core_manifest.read_text(encoding="utf-8"))
        if set(core["files"]) != native:
            raise ValueError("Unexpected native core in release")
    else:
        if core_manifest.exists() or any((source / file).exists() for file in native):
            raise ValueError("Unverified playback libraries in Public release")
        core = {"files": {}}
        native = set()
    binaries = {"YumeCream.exe"} | native
    for library in manifest["targets"][target].values():
        for kind in ("runtime", "native"):
            for asset in library.get(kind, {}):
                name = Path(asset).name
                if Path(name).suffix.lower() in (".dll", ".exe"):
                    binaries.add(name)
    if not native and binaries != {"YumeCream.exe", "YumeCream.dll", "e_sqlite3.dll", "Microsoft.Data.Sqlite.dll",
                                   "SQLitePCLRaw.batteries_v2.dll", "SQLitePCLRaw.core.dll", "SQLitePCLRaw.provider.e_sqlite3.dll"}:
        raise ValueError("Unexpected application dependencies in Public release")
    count = 0
    for name in sorted(binaries | configs):
        path = source / name
        if not plain(path):
            raise ValueError(f"Publish component is absent or a link: {name}")
        if name in native and hashlib.sha256(path.read_bytes()).hexdigest() != core["files"][name].lower():
            raise ValueError(f"Native component mismatch: {name}")
        shutil.copy2(path, app / name)
        count += 1
    dlls = {name.lower() for name in binaries}
    for locale in LOCALIZATIONS:
        local = source / locale
        if not plain(local, directory=True):
            continue
        for path in local.glob("*.resources.dll"):
            if plain(path) and path.name.lower().removesuffix(".resources.dll") + ".dll" in dlls:
                (app / locale).mkdir(exist_ok=True)
                shutil.copy2(path, app / locale / path.name)
                count += 1
    # Generate the marker instead of ever reading the source's profile tree.
    (app / "portable.flag").touch(exist_ok=False)
    version = next((entry.split("/", 1)[1] for entry in manifest["libraries"] if entry.startswith("YumeCream/")), "unknown")
    return version, count


def write_fixture(app, theme, sample, zoom):
    data = app / "Data"
    data.mkdir()
    header = {
        "Roots": [],
        "Prefs": {
            "Theme": theme, "UiZoomPercent": zoom, "StartupPage": "首页", "Offline": True, "WatchFolders": False,
            "BackupFolder": r"D:\番剧\备份",
            "BackgroundScan": False, "Resume": False, "ToTray": False, "RememberScreen": False,
            "AutoMetadata": False, "AutoCalendar": False, "AutoDiscovery": False,
            "NotifyAiring": False, "NotifyFinale": False, "NotifyLocal": False,
        },
        "FolderRules": [], "IgnoredPaths": [],
    }
    with closing(sqlite3.connect(data / "library.sqlite3")) as db:
        db.executescript("""
            CREATE TABLE records (
              kind TEXT NOT NULL, id TEXT NOT NULL, payload TEXT NOT NULL CHECK(json_valid(payload)),
              PRIMARY KEY(kind,id)
            );
            PRAGMA user_version=1;
        """)
        db.execute("INSERT INTO records VALUES (?,?,?)", ("library", "main", json.dumps(header)))
        if sample:
            season = {
                "Id": "navigation-sample", "Series": "北岸试验档案", "Name": "北岸试验档案",
                "Summary": "本地隔离导航验证用的虚构档案。", "Favorite": True, "Rating": 8,
                "Review": "这是一段用于检视字号和字形边缘的示例长评。\n所有内容都来自本次验证夹具。",
                "Episodes": [{"Id": "navigation-sample-e01", "Number": 1, "Name": "示例第一集", "Files": []}],
            }
            db.execute("INSERT INTO records VALUES (?,?,?)", ("season", season["Id"], json.dumps(season)))
        db.commit()


class Accessibility:
    def __init__(self, hwnd, run=None, uia=None, auto_focus=False):
        import comtypes.client
        import comtypes.gen

        if uia is None:
            uia_cache = run / "uia-bindings"
            uia_cache.mkdir()
            comtypes.gen.__path__[:] = [str(uia_cache)]
            comtypes.client.gen_dir = str(uia_cache)
            # Keep generated bindings in this invocation.
            uia = comtypes.client.GetModule(("{944DE083-8FB8-45CF-BCB7-C477ACB2F897}", 1, 0))
        self.client = comtypes.client.CreateObject(uia.CUIAutomation8, interface=uia.IUIAutomation2)
        self.client.AutoSetFocus = int(auto_focus)
        self.root = self.client.ElementFromHandle(hwnd)
        self.hwnd = hwnd
        self.uia = uia

    def find(self, name, control_type):
        condition = self.client.CreateAndCondition(
            self.client.CreatePropertyCondition(30005, name),
            self.client.CreatePropertyCondition(30003, control_type),
        )
        elements = self.root.FindAll(4, condition)
        return [element for i in range(elements.Length)
                if not (element := elements.GetElement(i)).CurrentIsOffscreen]

    def local_point(self, element):
        bounds = element.CurrentBoundingRectangle
        point = w.POINT((bounds.left + bounds.right) // 2, (bounds.top + bounds.bottom) // 2)
        desktop.checked(ScreenToClient(self.hwnd, c.byref(point)))
        return point.x, point.y

    def button(self, label):
        options = self.find(label, 50000)
        if len(options) != 1:
            raise RuntimeError(f"Expected one visible Button for {label}, found {len(options)}")
        return options[0]

    def verify(self, marker, dpi):
        if marker is None:
            return
        locations = [self.local_point(e) for e in self.find(marker, 50020)]
        if not any(x > 100 * dpi / 96 for x, _ in locations):
            raise RuntimeError(f"No visible page text matching {marker!r}. UIA locations: {locations}")

    def invoke_pattern(self, element):
        return element.GetCurrentPattern(10000).QueryInterface(self.uia.IUIAutomationInvokePattern)


def invoke_thread(private, hwnd, uia, label, auto_focus):
    ready, begin = Event(), Event()
    errors = []
    timing = {}

    def invoke_on_private_desktop():
        try:
            import comtypes

            desktop.checked(desktop.SetDesktop(private))
            comtypes.CoInitializeEx(comtypes.COINIT_MULTITHREADED)
            try:
                client = Accessibility(hwnd, uia=uia, auto_focus=auto_focus)
                button = client.button(label)
                pattern_started = perf_counter()
                pattern = client.invoke_pattern(button)
                timing["pattern_duration_ms"] = round((perf_counter() - pattern_started) * 1000, 2)
                ready.set()
                if begin.wait(3):
                    timing["started"] = perf_counter()
                    pattern.Invoke()
                    timing["returned"] = perf_counter()
            finally:
                comtypes.CoUninitialize()
        except Exception as error:
            errors.append(error)
            ready.set()

    worker = Thread(target=invoke_on_private_desktop, daemon=True)
    worker.start()
    if not ready.wait(4):
        raise TimeoutError(f"UI Automation worker did not find {label!r}")
    if errors:
        raise errors[0]
    return worker, begin, errors, timing


def page_pixels(frame, dpi):
    scale = dpi / 96
    return np.asarray(frame)[round(60 * scale):-round(14 * scale):2,
                             round(187 * scale):-round(10 * scale):2, :3].astype(np.int16)


def changed(a, b):
    if a.shape != b.shape:
        raise RuntimeError("The captured size changed during navigation")
    return int(np.count_nonzero(np.max(np.abs(a - b), axis=2) >= 7))


def measure(private, hwnd, automation, label, marker, arguments, dpi, previous, run, screenshot):
    element = automation.button(label)
    point = automation.local_point(element)
    frames = []
    captured = []
    worker, begin_invoke, errors, invocation = invoke_thread(private, hwnd, automation.uia, label, arguments.uia_auto_focus)
    threshold = max(24, previous.shape[0] * previous.shape[1] // 4500)
    last_frame = None
    seen_change = None
    started = perf_counter()
    begin_invoke.set()
    capture_errors = []
    normal_seconds = arguments.sample_window / 1000
    hard_end = started + max(6.0, normal_seconds + 1.5)
    while perf_counter() < hard_end:
        begin = perf_counter()
        try:
            frame, _ = desktop.shot(hwnd, 2)
        except OSError as error:
            capture_errors.append(str(error))
        else:
            complete = perf_counter()
            pixels = page_pixels(frame, dpi)
            old_delta = changed(previous, pixels)
            if seen_change is None and old_delta >= threshold:
                seen_change = complete
            frames.append((round((begin - started) * 1000, 2), round((complete - started) * 1000, 2), pixels, old_delta))
            if label in arguments.record and len(captured) < 32:
                captured.append(frame)
            last_frame = frame
            if seen_change is not None and complete - started >= normal_seconds and complete - seen_change >= .45:
                tail_ms = frames[-1][1] - 120
                tail = [frame for frame in frames if frame[1] >= tail_ms]
                if len(tail) >= 3 and all(changed(pixels, item[2]) <= 6 for item in tail[:-1]):
                    break
        sleep(max(0, arguments.interval / 1000 - (perf_counter() - begin)))
    worker.join(timeout=4)
    if worker.is_alive():
        raise TimeoutError(f"UI Automation did not finish activating {label!r}")
    if errors:
        raise errors[0]
    if not frames:
        raise RuntimeError("PrintWindow did not return any navigation frames")
    final = frames[-1]
    end = final[2]
    elapsed_invoke = {name: round((invocation[name] - started) * 1000, 2) for name in ("started", "returned")}
    if final[3] < threshold:
        last_frame.convert("RGB").save(run / f"failed-{screenshot}.png")
        raise RuntimeError(f"Click {label!r} at {point} did not measurably change page content. Invoke timing: {elapsed_invoke}")
    samples = [
        {"start_ms": a, "complete_ms": b, "pixels_different_from_previous": old_delta,
         "pixels_different_from_last": changed(end, pixels)}
        for a, b, pixels, old_delta in frames
    ]
    first = next(i for i, s in enumerate(samples) if s["pixels_different_from_previous"] >= threshold)
    # Check backwards so an intermediate static animation frame cannot be
    # mistaken for the final settled page.
    stable = len(samples) - 1
    while stable > first and samples[stable - 1]["pixels_different_from_last"] <= 6:
        stable -= 1
    confirmed_for_ms = samples[-1]["complete_ms"] - samples[stable]["complete_ms"]
    if confirmed_for_ms < 90:
        last_frame.convert("RGB").save(run / f"unstable-{screenshot}.png")
        raise RuntimeError(f"{label!r} had only {confirmed_for_ms:.0f} ms of stable frames. Invoke timing: {elapsed_invoke}")
    if not (run / f"{screenshot}.png").exists():
        last_frame.convert("RGB").save(run / f"{screenshot}.png")
    automation.verify(marker, dpi)
    if captured:
        folder = run / "frames" / screenshot
        folder.mkdir(parents=True, exist_ok=True)
        # Encode after sampling. Writing a PNG during the transition changes its observed cadence.
        for i, image in enumerate(captured):
            image.save(folder / f"{i:02d}.png", compress_level=2)
        (folder / "times.json").write_text(json.dumps([s["complete_ms"] for s in samples[:len(captured)]]), encoding="utf-8")
    return end, {
        "control": label, "uia_page_marker": marker, "target_client_px": point,
        "first_visual_change_ms": samples[first]["complete_ms"],
        "first_stable_frame_ms": samples[stable]["complete_ms"],
        "tail_stable_ms": round(confirmed_for_ms, 2), "sample_count": len(samples),
        "invoke_pattern_prepare_ms": invocation["pattern_duration_ms"],
        "invoke_ms_from_request": elapsed_invoke,
        "median_capture_ms": round(median(item["complete_ms"] - item["start_ms"] for item in samples), 2),
        "median_interval_ms": round(median(samples[i]["complete_ms"] - samples[i - 1]["complete_ms"]
                                           for i in range(1, len(samples))), 2),
        "capture_errors": capture_errors, "samples": samples,
    }


def run_app(app, run, arguments, version):
    isolate = desktop
    desktop_name = "YumeCreamNav" + uuid4().hex
    old = isolate.checked(isolate.GetThreadDesktop(isolate.GetThreadId()))
    private = isolate.checked(isolate.CreateDesktop(desktop_name, None, None, 0, 0x00FF, None))
    process = isolate.Process()
    hwnd = None
    dpi_before = None
    try:
        isolate.checked(isolate.SetDesktop(private))
        dpi_before = isolate.SetDpi(isolate.H(-4))
        startup = isolate.Startup()
        startup.size = c.sizeof(startup)
        startup.desktop = desktop_name
        startup.flags = 1
        startup.show = 4
        isolate.checked(isolate.CreateProc(str(app / "YumeCream.exe"), None, None, None, False, 0, None,
                                           str(app), c.byref(startup), c.byref(process)))
        deadline = perf_counter() + 12
        while perf_counter() < deadline:
            hwnd = isolate.find(process.pid)
            if hwnd and isolate.IsVisible(hwnd):
                break
            if isolate.Wait(process.handle, 0) == 0:
                raise RuntimeError("The isolated application exited before it showed a window")
            sleep(.025)
        else:
            raise TimeoutError("The test window did not appear on the private desktop")
        dpi = isolate.GetDpi(hwnd)
        width, height = (round(dimension * dpi / 96) for dimension in arguments.size)
        isolate.checked(SetWindowPos(hwnd, None, 50, 50, width, height, 0x0014))
        sleep(0.70)
        automation = Accessibility(hwnd, run)
        home_marker = "北岸试验档案" if arguments.sample else RAIL[0][1]
        automation.verify(home_marker, dpi)
        initial, bounds = isolate.shot(hwnd, 2)
        initial.convert("RGB").save(run / "00-初始首页.png")
        previous = page_pixels(initial, dpi)
        output = []
        route = RAIL[1:] + [("首页", home_marker)]

        def go(label, marker, screenshot, lap):
            nonlocal previous
            previous, result = measure(private, hwnd, automation, label, marker, arguments, dpi, previous, run, screenshot)
            result.update(round=lap, screenshot=screenshot + ".png")
            output.append(result)
            print(f"{lap} {label} first={result['first_visual_change_ms']:.2f} ms "
                  f"stable={result['first_stable_frame_ms']:.2f} ms samples={result['sample_count']}", flush=True)
            (run / "samples.json").write_text(json.dumps(output, ensure_ascii=False, indent=2), encoding="utf-8")

        for lap in range(1, arguments.rounds + 1):
            for index, (label, marker) in enumerate(route, start=1):
                go(label, marker, f"{index:02d}-{label}", lap)
        if arguments.settings_tabs:
            go("设置", "启动与退出", "07-设置", 0)
            for index, (label, marker) in enumerate(SETTINGS[1:], start=8):
                go(label, marker or f"YumeCream   {version}", f"{index:02d}-设置-{label}", 0)
        if arguments.sample:
            go("番剧库", "番剧库", "01-番剧库", 0)
            go("北岸试验档案  ·  第 1 季", "北岸试验档案", "20-剧集详情", 0)
            go("资料", "编辑资料", "21-番剧资料", 0)
            go("我的评价", "个人评分", "22-我的评价", 0)
        main_results = [result for result in output if result["round"] > 0]
        timing_by_page = []
        for label, _ in route:
            entries = [item for item in main_results if item["control"] == label]
            timing_by_page.append({
                "page": label, "n": len(entries),
                "median_first_visual_change_ms": median(item["first_visual_change_ms"] for item in entries),
                "median_first_stable_frame_ms": median(item["first_stable_frame_ms"] for item in entries),
            })
        return {
            "dpi": dpi, "window_bounds_px": bounds, "capture": "PrintWindow(PW_RENDERFULLCONTENT)",
            "desktop": "New private Win32 desktop. Never switched into view.",
            "activation": "UI Automation Invoke on the actual WPF Button, in a separate private-desktop MTA thread",
            "uia_auto_focus": arguments.uia_auto_focus,
            "nominal_sample_interval_ms": arguments.interval,
            "capture_window_ms": arguments.sample_window,
            "limitation": (
                "Times are capture completion times from posting the button action. They include queue and capture "
                "latency, and do not measure DWM presentation or input-device latency. The first stable frame is "
                "estimated retrospectively from the matching tail of the sampled content region."
            ),
            "navigation_medians": timing_by_page,
            "results": [{key: value for key, value in result.items() if key != "samples"} for result in output],
        }
    finally:
        if process.handle:
            if hwnd:
                isolate.PostMessage(hwnd, 0x10, 0, 0)
            if isolate.Wait(process.handle, 3000) != 0:
                isolate.Terminate(process.handle, 3)
                isolate.Wait(process.handle, 3000)
            isolate.CloseHandle(process.handle)
            isolate.CloseHandle(process.thread)
        if dpi_before:
            isolate.SetDpi(dpi_before)
        isolate.SetDesktop(old)
        isolate.CloseDesktop(private)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("app_directory", type=Path)
    parser.add_argument("--label", default="navigation")
    parser.add_argument("--theme", default="浅灰", choices=["浅灰", "深灰"])
    parser.add_argument("--rounds", default=3, type=int)
    parser.add_argument("--zoom", default=100, type=int, choices=range(80,151,5))
    parser.add_argument("--size", nargs=2, metavar=("WIDTH_DIP", "HEIGHT_DIP"), default=(1232, 760), type=int)
    parser.add_argument("--interval", default=16, type=int, help="Requested milliseconds between capture starts")
    parser.add_argument("--sample-window", default=1000, type=int, help="Milliseconds sampled after each activation")
    parser.add_argument("--uia-auto-focus", action="store_true", help="Diagnostic variant that permits UI Automation focus changes")
    parser.add_argument("--settings-tabs", action="store_true")
    parser.add_argument("--record", action="append", default=[], metavar="LABEL",
                        help="Retain up to 32 real frames for a given button label")
    parser.add_argument("--sample", action="store_true", help="Generate one fictional archive, without media")
    arguments = parser.parse_args()
    if not arguments.label or any(not (letter.isalnum() or letter in ".-_") for letter in arguments.label):
        parser.error("--label must contain letters, digits or .-_")
    if arguments.rounds < 1 or min(arguments.size) < 540 or arguments.interval < 5 or arguments.sample_window < 350:
        parser.error("Invalid rounds, dimensions or sampling window")
    source = arguments.app_directory.absolute()
    if not plain(source, directory=True):
        parser.error("Supply the published app directory as a regular, non-reparse directory")
    run = BASE / f"{arguments.label}-{uuid4().hex[:8]}"
    run.mkdir(parents=True)
    app = run / "app"
    app.mkdir()
    print(f"Evidence directory: {run}", flush=True)
    try:
        version, count = make_copy(source, app)
        write_fixture(app, arguments.theme, arguments.sample, arguments.zoom)
        summary = run_app(app, run, arguments, version)
        summary.update(version=version, zoom=arguments.zoom, copied_program_files=count, theme=arguments.theme,
                       fixture="fictional sample" if arguments.sample else "empty profile", rounds=arguments.rounds)
        (run / "summary.json").write_text(json.dumps(summary, ensure_ascii=False, indent=2), encoding="utf-8")
        print(f"PASS {version}: {len(summary['results'])} verified transitions", flush=True)
    finally:
        resolved = app.resolve()
        if resolved.parent == run.resolve() and resolved.parent.parent == BASE and resolved.name == "app":
            shutil.rmtree(resolved)


if __name__ == "__main__":
    main()
