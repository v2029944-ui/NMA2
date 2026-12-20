"""Compare two isolated build folders and retain every observation. Python 3.10+."""

import csv
import hashlib
import io
import json
import os
import platform
import statistics
import subprocess
import sys
import traceback
from pathlib import Path

SIZES = (150, 1000, 10_000)
LINKS = (0, 1, 16)
PAIRS = 6
VISITS = 10
PROBE = "Nma2.UpdateReview.dll"
MODULE = "NexusMods.Features.Updates.dll"


def execute(folder, *args):
    process = subprocess.run(
        ["dotnet", str(folder / PROBE), *map(str, args)],
        cwd=folder, text=True, encoding="utf-8", capture_output=True, timeout=180,
        creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
    )
    if process.returncode or process.stderr:
        raise RuntimeError(f"Probe returned {process.returncode}\n{process.stderr}")
    return process.stdout


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def execution_environment(folder):
    options = json.loads((folder / "Nma2.UpdateReview.runtimeconfig.json").read_bytes())["runtimeOptions"]
    if not isinstance(options, dict) or not options.get("tfm"):
        raise ValueError("Missing runtime configuration")
    observed = json.loads(execute(folder, "--environment"))
    if not isinstance(observed, dict) or not observed.get("Runtime") or not observed.get("ProcessorCount"):
        raise ValueError("Missing process runtime information")
    return {"runtimeOptions": options, "process": observed}


def preflight(folders):
    info = {
        "os": platform.platform(), "machine": platform.machine(), "cpu": platform.processor(),
        "logical_processors": os.cpu_count(), "dotnet_processor_count": os.getenv("DOTNET_PROCESSOR_COUNT"),
        "pairs": PAIRS, "visits": VISITS, "sizes": SIZES, "links": LINKS,
    }
    expected = None
    shared = ("NexusMods.Sdk.dll", "Nma2.UpdateReview.deps.json", "NexusMods.MnemonicDB.Abstractions.dll")
    for name, folder in folders.items():
        for file in (PROBE, MODULE, *shared, "Nma2.UpdateReview.runtimeconfig.json"):
            if not (folder / file).is_file():
                raise FileNotFoundError(file)
        info[name] = {"probe_sha256": digest(folder / PROBE), "module_sha256": digest(folder / MODULE),
                      "dependencies": {file: digest(folder / file) for file in shared}}
    for key in ("probe_sha256", "dependencies"):
        if info["before"][key] != info["after"][key]:
            raise ValueError(f"Different {key} in benchmark folders")
    for name, folder in folders.items():
        info[name].update(execution_environment(folder))
    if info["before"]["runtimeOptions"] != info["after"]["runtimeOptions"]:
        raise ValueError("Different runtimeOptions. Rebuild both variants with the same runtime configuration.")
    if info["before"]["process"] != info["after"]["process"]:
        raise ValueError("Different runtime, processor or GC configurations.")
    for folder in folders.values():
        graphs = execute(folder, "--graphs").splitlines()
        if len(graphs) != 1024 or any(not line.startswith(f"{i},") for i, line in enumerate(graphs)):
            raise ValueError("Graph comparison was incomplete")
        if expected is not None and graphs != expected:
            for i, (old, new) in enumerate(zip(expected, graphs)):
                if old != new:
                    raise ValueError(f"Different ordered choices, targets or messages for graph {i}")
        expected = graphs
    info["graphs_sha256"] = hashlib.sha256("\n".join(expected).encode()).hexdigest()
    return info


def collect(folders, destination):
    destination.mkdir(exist_ok=False)
    info = preflight(folders)
    (destination / "environment.json").write_text(json.dumps(info, indent=2) + "\n", encoding="utf-8")
    order = 0
    columns = None
    expected = {}
    with (destination / "visits.csv").open("x", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream, lineterminator="\n")
        for pair in range(1, PAIRS + 1):
            for size in SIZES:
                for links in LINKS:
                    for name in (("before", "after") if pair % 2 else ("after", "before")):
                        order += 1
                        reader = csv.DictReader(io.StringIO(execute(folders[name], size, links, VISITS)))
                        if columns is None:
                            columns = reader.fieldnames
                            if not columns or len(set(columns)) != len(columns) or not all(columns):
                                raise ValueError("Invalid CSV columns")
                            writer.writerow(["order", "pair", "variant", "rows", "links", *columns])
                        elif columns != reader.fieldnames:
                            raise ValueError(f"Different CSV columns for process {order}")
                        samples = list(reader)
                        if len(samples) != VISITS:
                            raise ValueError(f"Missing visits for process {order}")
                        for visit, sample in enumerate(samples, 1):
                            if None in sample or None in sample.values():
                                raise ValueError(f"Invalid CSV row for process {order}")
                            if int(sample["visit"]) != visit:
                                raise ValueError(f"Unexpected visit for process {order}")
                            result = sample["result_sha256"]
                            if not result or expected.setdefault((size, links), result) != result:
                                raise ValueError(f"Result changed for process {order}, visit {visit}")
                            writer.writerow([order, pair, name, size, links, *sample.values()])
                        stream.flush()
    summarize(destination)


def summarize(destination):
    with (destination / "visits.csv").open(encoding="utf-8", newline="") as stream:
        data = list(csv.DictReader(stream))
    if len(data) != PAIRS * 2 * len(SIZES) * len(LINKS) * VISITS:
        raise ValueError("Incomplete measurements")
    print("rows links stage variant elapsed_ms[min..max] allocated_bytes CPU_ms_per_process")
    for size in SIZES:
        for links in LINKS:
            group = [s for s in data if int(s["rows"]) == size and int(s["links"]) == links]
            for stage, visits in (("first", [1]), ("return", [2]), ("repeat", range(3, VISITS + 1))):
                for name in ("before", "after"):
                    per_process = [
                        [s for s in group if s["variant"] == name and int(s["pair"]) == i and int(s["visit"]) in visits]
                        for i in range(1, PAIRS + 1)
                    ]
                    if any([int(s["visit"]) for s in samples] != list(visits) for samples in per_process):
                        raise ValueError("Missing, reordered or repeated visit")
                    times = [statistics.median(float(s["elapsed_ms"]) for s in samples) for samples in per_process]
                    allocated = [statistics.median(int(s["allocated_bytes"]) for s in samples) for samples in per_process]
                    cpu = [sum(float(s["cpu_ms"]) for s in samples) for samples in per_process]
                    print(size, links, stage, name,
                          f"{statistics.median(times):.4f}[{min(times):.4f}..{max(times):.4f}]",
                          f"{statistics.median(allocated):.0f}", f"{statistics.median(cpu):.4f}")


def main():
    if len(sys.argv) == 3 and sys.argv[1] == "--summary":
        summarize(Path(sys.argv[2]))
    elif len(sys.argv) == 4:
        collect({"before": Path(sys.argv[1]).resolve(), "after": Path(sys.argv[2]).resolve()}, Path(sys.argv[3]))
    else:
        raise ValueError("Pass BEFORE_DIR AFTER_DIR NEW_REPORT_DIR or --summary REPORT_DIR")


if __name__ == "__main__":
    try:
        if os.name == "nt":
            import ctypes
            kernel = ctypes.windll.kernel32
            kernel.SetErrorMode(kernel.GetErrorMode() | 0x8003)
        main()
    except Exception:
        traceback.print_exc()
        sys.exit(1)
