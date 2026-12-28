"""Collect timings on the same Windows host as the tests. Only allowlisted fields leave the logs.

Use --launch from several StartupChecks runs with identical arguments in order.
First run and repeat runs are compared without flushing the OS cache. Supply
--navigation from NavigationChecks --rounds 2, --shell from RunShellChecks
-PerformanceOnly, --scale from RunScaleChecks and --handoff from
BundledPlayback with YC_HANDOFF_ROUNDS=6 (or more). Write to --output FILE.json.
--require-complete rejects missing/incomplete measurements, never slow machines.
"""
import argparse
import codecs
from datetime import datetime, timezone
import json
import math
import os
from pathlib import Path
import platform
import re
import statistics
import sys
import tempfile


NUMBER = r"[0-9]+(?:[.,][0-9]+)?"
VERSION = r"[0-9]+(?:\.[0-9]+){2,3}"


def read(path):
    data = path.read_bytes()
    utf16 = data.startswith((codecs.BOM_UTF16_LE, codecs.BOM_UTF16_BE))
    return data.decode("utf-16" if utf16 else "utf-8-sig").replace("\r\n", "\n")


def number(value):
    result = float(value.replace(",", "."))
    if not math.isfinite(result):
        raise ValueError("invalid measurement")
    return result


def stats(values):
    samples = sorted(values)
    if not samples:
        return {"n": 0}
    return {"n": len(samples), "p50": round(statistics.median(samples), 3),
            "p95": samples[math.ceil(.95 * len(samples)) - 1], "max": samples[-1]}


def startup(text):
    keys = ("first_main_hwnd_ms", "first_visible_content_ms", "first_settled_content_ms")
    groups = {}
    decoder = json.JSONDecoder()
    cursor = 0
    incomplete = 0
    for marker in re.finditer(r"^[ \t]*\{", text, re.MULTILINE):
        if marker.start() < cursor:
            continue
        try:
            data, cursor = decoder.raw_decode(text, marker.end() - 1)
        except json.JSONDecodeError:
            incomplete += 1
            continue
        fixture = data.get("fixture")
        if (not isinstance(fixture, dict) or type(data.get("dpi")) is not int or
                fixture.get("theme") not in ("浅灰", "深灰", "跟随系统") or
                fixture.get("startup_page") not in ("首页", "番剧库") or
                type(fixture.get("maximized")) is not bool or
                any(type(data.get(k)) not in (int, float) or not math.isfinite(data[k]) or data[k] < 0 for k in keys)):
            incomplete += 1
            continue
        group = fixture["theme"], fixture["startup_page"], fixture["maximized"], data["dpi"]
        groups.setdefault(group, []).append({k: data[k] for k in keys})

    rows = [{"theme": theme, "page": page, "maximized": maximized, "dpi": dpi, "runs": len(runs),
             "first": runs[0], "repeats": {k: stats(r[k] for r in runs[1:]) for k in keys}}
            for (theme, page, maximized, dpi), runs in groups.items()]
    return {"complete": not incomplete and any(r["runs"] >= 2 for r in rows), "incomplete_runs": incomplete,
            "conditions": "First vs repeated process launches. No OS cache eviction.", "groups": rows}


def navigation(text):
    transition = re.compile(rf"([0-9]+) .+ first=({NUMBER}) ms stable=({NUMBER}) ms samples=([0-9]+)")
    done = re.compile(rf"PASS ({VERSION}): ([0-9]+) verified transitions")
    runs = []
    rounds = {}
    for line in text.splitlines():
        item = transition.fullmatch(line)
        if item:
            # Never emit the window/page title. It could include a local media title.
            rounds.setdefault(int(item[1]), []).append((number(item[2]), number(item[3]), int(item[4])))
        elif verified := done.fullmatch(line):
            measurements = [{"round": index, "first_ms": stats(t[0] for t in data),
                             "stable_ms": stats(t[1] for t in data), "frames": sum(t[2] for t in data)}
                            for index, data in rounds.items()]
            n = sum(map(len, rounds.values()))
            runs.append({"version": verified[1], "n": n, "verified": n > 0 and int(verified[2]) == n,
                         "repeated": 1 in rounds and 2 in rounds, "rounds": measurements})
            rounds = {}
    return {"complete": not rounds and all(r["verified"] for r in runs) and any(r["repeated"] for r in runs),
            "runs": runs}


def shell(text):
    memory = re.compile(rf"(ready|lap [0-9]+|after GC) workingSet=({NUMBER}) MiB private=({NUMBER}) MiB managed=({NUMBER}) MiB")
    layout = re.compile(rf"warm layout p50=({NUMBER}) ms p95=({NUMBER}) ms allocatedOnUI=({NUMBER}) MiB")
    runs = []
    current = None
    for line in text.splitlines():
        if ready := re.fullmatch(rf"Ready ({NUMBER}) ms seasons=([0-9]+)", line):
            current = {"ready_ms": number(ready[1]), "seasons": int(ready[2]), "memory": []}
        if current is None:
            continue
        if m := memory.fullmatch(line):
            current["memory"].append({"stage": m[1], "working_set_mib": number(m[2]),
                                      "private_mib": number(m[3]), "managed_mib": number(m[4])})
        elif row := layout.fullmatch(line):
            current["warm_layout_ms"] = {"p50": number(row[1]), "p95": number(row[2])}
            current["allocated_on_ui_mib"] = number(row[3])
        elif line == "PASS SEEDED":
            current = None
        elif line == "PASS PERF":
            runs.append(current)
            current = None
    complete = all("warm_layout_ms" in r and {"ready", "lap 0", "after GC"} <=
                   {s["stage"] for s in r["memory"]} for r in runs)
    return {"complete": bool(runs) and complete and current is None, "runs": runs}


def scale(text):
    operation = re.compile(rf"(Home|Library|Favorite|FindHan|FindPinYin|FindWarm|WarmLatin|History|Filter|FullSave) ms=({NUMBER}) allocatedMiB=({NUMBER})")
    memory = re.compile(rf"lap([0-9]+) privateMiB=({NUMBER}) workingSetMiB=({NUMBER}) managedMiB=({NUMBER})")
    runs = []
    current = None
    for line in text.splitlines():
        if opening := re.fullmatch(rf"OpenMs=({NUMBER}) seasons=([0-9]+)", line):
            current = {"open_ms": number(opening[1]), "seasons": int(opening[2]), "memory": [], "actions": {}}
        if current is None:
            continue
        if item := operation.fullmatch(line):
            current["actions"][item[1]] = {"ms": number(item[2]), "allocated_mib": number(item[3])}
        elif m := memory.fullmatch(line):
            current["memory"].append({"lap": int(m[1]), "private_mib": number(m[2]),
                                      "working_set_mib": number(m[3]), "managed_mib": number(m[4])})
        elif row := re.fullmatch(rf"Layout P50=({NUMBER}) P95=({NUMBER})", line):
            current["layout_ms"] = {"p50": number(row[1]), "p95": number(row[2])}
        elif line == "PASS SEED":
            current = None  # Initial creation isn't a reopen measurement.
        elif line == "PASS SCALE":
            runs.append(current)
            current = None
    complete = all("layout_ms" in r and "Library" in r["actions"] and len(r["memory"]) >= 2 for r in runs)
    return {"complete": any(r["seasons"] >= 1000 for r in runs) and complete and current is None, "runs": runs}


def handoff(text):
    keys = ("handles", "privateBytes", "workingSet", "managedBytes", "liveWeak", "tracked")
    sample = re.compile(r"HANDOFF round=([0-9]+) gc=(True|False)" +
                        "".join(rf" {key}=([0-9]+)" for key in keys))
    duration = re.compile(r"OK handoff ([0-9]+) closed, private state intact, ms=([0-9]+)")
    rows, times, runs = [], [], []
    for line in text.splitlines():
        if point := sample.fullmatch(line):
            row = {"round": int(point[1]), "after_gc": point[2] == "True"}
            row.update(zip(keys, map(int, point.groups()[2:])))
            rows.append(row)
        elif elapsed := duration.fullmatch(line):
            times.append((int(elapsed[1]), int(elapsed[2])))
        elif passed := re.fullmatch(r"PASS HANDOFF ([0-9]+) rounds", line):
            n = int(passed[1])
            recorded = [(row["round"], row["after_gc"]) for row in rows]
            complete = (1 <= n <= 30 and [t[0] for t in times] == list(range(1, n + 1)) and
                        recorded == [(0, True)] + [(i, False) for i in range(1, n + 1)] + [(n, True)])
            delta = {k: rows[-1][k] - rows[0][k] for k in keys[:4]} if complete else None
            runs.append({"complete": complete, "rounds": n, "duration_ms": stats(t[1] for t in times),
                         "samples": rows, "gc_delta": delta})
            rows, times = [], []
    return {"complete": not rows and not times and all(r["complete"] for r in runs)
            and any(r["rounds"] >= 2 for r in runs), "runs": runs}


SOURCES = {"launch": startup, "navigation": navigation, "shell": shell, "scale": scale, "handoff": handoff}


def environment():
    # Avoid platform.uname(), CPU brand strings, absolute paths, usernames, etc.
    version = sys.getwindowsversion() if sys.platform == "win32" else None
    architecture = platform.machine().lower()
    return {"system": "Windows" if version else "non-windows",
            "windows_build": version.build if version else None,
            "architecture": architecture if architecture in ("amd64", "x86_64", "arm64", "x86") else "unknown",
            "logical_processors": os.cpu_count(), "python": platform.python_version()}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in SOURCES:
        parser.add_argument("--" + key, type=Path, metavar="LOG", required=True)
    parser.add_argument("--output", type=Path, metavar="FILE.json")
    parser.add_argument("--require-complete", action="store_true")
    args = parser.parse_args()
    result = {"schema": 1, "aggregated_utc": datetime.now(timezone.utc).isoformat(),
              "aggregation_host": environment(), "thresholds_enforced": False}
    for key, parse in SOURCES.items():
        try:
            data = read(getattr(args, key))
            result[key] = parse(data)
            if re.search(r"^(?:FAIL(?:\s|$)|Traceback \(most recent call last\):)", data, re.MULTILINE):
                result[key]["complete"] = False
        except (OSError, ValueError, OverflowError, RecursionError):
            parser.error(f"Cannot read measurements for --{key}")
    versions = sorted({r["version"] for r in result["navigation"]["runs"]})
    result["navigation_versions"] = versions
    missing = [name for name in SOURCES if not result[name]["complete"]]
    if len(versions) > 1:
        missing.append("version_mismatch")
    result["incomplete"] = missing
    payload = json.dumps(result, indent=2, ensure_ascii=False, allow_nan=False) + "\n"
    if not args.output:
        sys.stdout.buffer.write(payload.encode("utf-8"))
    else:
        if args.output.suffix.lower() != ".json" or any(
                args.output.resolve() == getattr(args, k).resolve() for k in SOURCES):
            parser.error("Use a separate JSON output file.")
        temp = None
        try:
            with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=args.output.parent, delete=False) as f:
                temp = Path(f.name)
                f.write(payload)
            temp.replace(args.output)
        finally:
            if temp:
                temp.unlink(missing_ok=True)
        print("Coverage: " + ("incomplete " + ", ".join(missing) if missing else "all five sources"))
    return 1 if args.require_complete and missing else 0


if __name__ == "__main__":
    raise SystemExit(main())
