"""Run only a freshly compiled Windows fixture. Python 3.10+."""

import argparse
import csv
import ctypes
import hashlib
import io
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys
import tempfile
import time
import traceback

PROBE = "Nma2.ProfileApply.dll"
SYNC = "NexusMods.Abstractions.Loadouts.Synchronizers.dll"
STEPS = ("apply", "unchanged", "switch", "return")


def new_process(folder, size, space):
    env = os.environ.copy()
    tmp = folder / "tmp"
    tmp.mkdir()
    env.update(NMA2_PORTABLE="1", NMA2_PROBE_ROOT=str(folder), TEMP=str(tmp), TMP=str(tmp))
    for variable in ("NEXUS_API_KEY", "NMA2_OAUTH_CLIENT_ID"):
        env.pop(variable, None)
    peak = total = 0
    with (folder / "stdout.log").open("xb") as out, (folder / "stderr.log").open("xb") as err:
        with subprocess.Popen(["dotnet", str(folder / PROBE), str(size)], env=env, cwd=folder,
                              stdout=out, stderr=err, creationflags=subprocess.CREATE_NO_WINDOW) as child:
            try:
                deadline = time.monotonic() + 900
                while child.poll() is None:
                    if time.monotonic() >= deadline:
                        raise TimeoutError("Measurement exceeded 15 minutes")
                    if space:
                        peak = max(peak, fixture_bytes(folder))
                        total += 1
                    time.sleep(0.1)
            except BaseException:
                child.kill()
                child.wait()
                raise
    errors = (folder / "stderr.log").read_text(encoding="utf-8", errors="replace")
    if child.returncode != 0 or errors:
        raise RuntimeError(f"Run failed ({child.returncode})\n{errors}")

    data = (folder / "stdout.log").read_text(encoding="utf-8-sig")
    records = list(csv.DictReader(io.StringIO(data)))
    if [sample.get("step") for sample in records] != list(STEPS):
        raise ValueError("Incomplete results or extra output")
    return records, peak, total


def fixture_bytes(folder):
    total = 0
    for path in folder.iterdir():
        if not path.name.startswith(("NexusMods.Games.TestFramework-", "DataModel.", "NMA2", "tmp")):
            continue
        for parent, _, files in os.walk(path):
            for name in files:
                try:
                    total += (Path(parent) / name).stat().st_size
                except FileNotFoundError:
                    pass  # A staged file was already published.
    return total


def main():
    if os.name != "nt":
        raise OSError("Windows I/O counters required")
    kernel = ctypes.windll.kernel32
    kernel.SetErrorMode(kernel.GetErrorMode() | 0x8003)
    parser = argparse.ArgumentParser()
    parser.add_argument("build", type=Path)
    parser.add_argument("report", type=Path)
    parser.add_argument("--sizes", nargs="+", type=int, choices=(150, 1000, 10000), default=(150, 1000, 10000))
    parser.add_argument("--runs", type=int, choices=range(1, 11), default=3)
    parser.add_argument("--space", action="store_true", help="Collect logical layout size separately from timings")
    args = parser.parse_args()
    build = args.build.resolve(strict=True)
    report = args.report.resolve()
    if report.is_relative_to(build) or (build / "NMA2").exists() or (build / "tmp").exists():
        raise ValueError("Use an untouched build and a separate report directory")
    for name in (PROBE, SYNC, "Nma2.ProfileApply.deps.json", "Nma2.ProfileApply.runtimeconfig.json",
                 "NexusMods.Sdk.dll", "NexusMods.Games.TestFramework.dll", "NexusMods.Games.RedEngine.dll",
                 "NexusMods.DataModel.dll", "NexusMods.StandardGameLocators.TestHelpers.dll", "duckdb.dll",
                 "rocksdb.dll", "xunit.abstractions.dll", "NexusMods.Archives.Nx.dll", "coreclr.dll"):
        if not (build / name).is_file():
            raise FileNotFoundError(name)
    if any(path.is_symlink() or path.stat().st_file_attributes & 0x400 for path in build.rglob("*")):
        raise ValueError("Build contains redirected entries")

    report.mkdir(exist_ok=False)
    info = {
        "os": platform.platform(), "cpu": platform.processor(), "logical_processors": os.cpu_count(),
        "dotnet_processor_count": os.getenv("DOTNET_PROCESSOR_COUNT"), "sizes": args.sizes, "runs": args.runs,
        "probe_sha256": hashlib.sha256((build / PROBE).read_bytes()).hexdigest(),
        "synchronizer_sha256": hashlib.sha256((build / SYNC).read_bytes()).hexdigest(),
        "space_only": args.space,
    }
    (report / "environment.json").write_text(json.dumps(info, indent=2) + "\n", encoding="utf-8")
    with (report / "profiles.csv").open("x", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream, lineterminator="\n")
        order = 0
        for run in range(1, args.runs + 1):
            for size in (args.sizes if run % 2 else reversed(args.sizes)):
                order += 1
                with tempfile.TemporaryDirectory(prefix="apply-", dir=report) as directory:
                    root = Path(directory).resolve(strict=True)
                    if root.parent != report:
                        raise ValueError("Unsafe temporary directory")
                    folder = root / "app"
                    shutil.copytree(build, folder)
                    records, peak, samples = new_process(folder, size, args.space)
                    if order == 1:
                        fields = ["logical_bytes", "samples"] if args.space else list(records[0])
                        writer.writerow(["order", "run", "files", *fields])
                    if args.space:
                        if not peak:
                            raise ValueError("No observed fixture files")
                        writer.writerow([order, run, size, peak, samples])
                    else:
                        for record in records:
                            writer.writerow([order, run, size, *record.values()])
                    stream.flush()
                    print(f"{run}: {size} files verified", flush=True)


if __name__ == "__main__":
    try:
        main()
    except Exception:
        traceback.print_exc()
        sys.exit(1)
