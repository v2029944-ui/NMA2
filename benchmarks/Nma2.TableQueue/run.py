"""Measure Avalonia's input queue and table readiness in separate headless processes."""

import csv
import hashlib
import io
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
import traceback

PROBE = "Nma2.TableQueue.dll"
ADAPTER = "NexusMods.App.UI.dll"
SIZES = (150, 1000, 10_000)
PAIRS = 4


def run(folder, count, batch):
    process = subprocess.run(
        ["dotnet", str(folder / PROBE), str(count), str(batch)], cwd=folder,
        capture_output=True, text=True, encoding="utf-8", timeout=180,
        creationflags=subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0,
    )
    if process.returncode or process.stderr:
        raise RuntimeError(f"Probe returned {process.returncode}\n{process.stderr}")
    samples = list(csv.DictReader(io.StringIO(process.stdout)))
    if [row.get("visit") for row in samples] != ["1", "2", "3", "4", "5"]:
        raise ValueError("Incomplete observations")
    for sample in samples:
        waits = sample["input_samples_ms"].split("|")
        if len(waits) != (count + batch - 1) // batch or max(map(float, waits)) != float(sample["max_input_ms"]):
            raise ValueError("Incomplete input series")
    return samples


def main():
    if len(sys.argv) != 3:
        raise ValueError("Expected a fresh build folder and a new report folder")
    if os.name == "nt":
        import ctypes
        kernel = ctypes.windll.kernel32
        kernel.SetErrorMode(kernel.GetErrorMode() | 0x8003)
    folder = Path(sys.argv[1]).resolve(strict=True)
    for name in (PROBE, ADAPTER, "Nma2.TableQueue.runtimeconfig.json", "Nma2.TableQueue.deps.json",
                 "Avalonia.Headless.dll", "NSubstitute.dll", "R3.dll", "Avalonia.Controls.TreeDataGrid.dll"):
        if not (folder / name).is_file():
            raise FileNotFoundError(name)
    report = Path(sys.argv[2]).resolve()
    report.mkdir(exist_ok=False)
    info = {
        "os": platform.platform(), "cpu": platform.processor(), "logical_processors": os.cpu_count(),
        "dotnet_processor_count": os.getenv("DOTNET_PROCESSOR_COUNT"), "sizes": SIZES, "pairs": PAIRS,
        "probe_sha256": hashlib.sha256((folder / PROBE).read_bytes()).hexdigest(),
        "adapter_sha256": hashlib.sha256((folder / ADAPTER).read_bytes()).hexdigest(),
    }
    (report / "environment.json").write_text(json.dumps(info, indent=2) + "\n", encoding="utf-8")
    with (report / "queue.csv").open("x", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream, lineterminator="\n")
        order = 0
        for pair in range(1, PAIRS + 1):
            for count in SIZES:
                for batch in ((count, 128) if pair % 2 else (128, count)):
                    order += 1
                    samples = run(folder, count, batch)
                    if order == 1:
                        writer.writerow(["order", "pair", "rows", "batch_size", *samples[0]])
                    for sample in samples:
                        writer.writerow([order, pair, count, batch, *sample.values()])
                    stream.flush()


if __name__ == "__main__":
    try:
        main()
    except Exception:
        traceback.print_exc()
        sys.exit(1)
