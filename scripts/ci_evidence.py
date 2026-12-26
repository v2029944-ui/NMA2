"""Check complete test inventories. Only a bounded public summary leaves the runner."""
import csv
import json
import os
from pathlib import Path
import re
import sys
import traceback

from ci_coverage import NS, inventory, one, parse, passive, read, require, select_reports, sha

ROOT = Path(__file__).resolve().parents[1]
COUNTS = {"windows": (20, 1510), "linux": (9, 800)}
JOBS = ("windows", "windows-dd2", "linux", "manifest-win-x64", "manifest-linux-x64")


def cases(path, backend):
    doc = parse(path)
    require(doc.tag == NS + "TestRun", "TRX root")
    summary = one(doc, "ResultSummary")
    rows = one(doc, "Results").findall(NS + "UnitTestResult")
    counts = one(summary, "Counters").attrib
    require(rows and summary.get("outcome") == "Completed", "incomplete run")
    keys = {"total", "executed", "passed"}
    require(keys <= counts.keys() and all(int(n) == (len(rows) if key in keys else 0)
                                         for key, n in counts.items()), "invalid counters")
    require(all(r.get("outcome") == "Passed" and r.get("testName", "").strip() for r in rows),
            "incomplete test")
    names = [r.attrib["testName"] for r in rows]
    if backend:
        methods = {}
        for test in one(doc, "TestDefinitions").findall(NS + "UnitTest"):
            method = one(test, "TestMethod").attrib
            prefix = method["codeBase"].replace("\\", "/").rsplit("/", 1)[0] + "/Resources/"
            require(test.attrib["id"] not in methods, "duplicate method")
            methods[test.attrib["id"]] = (method["name"], method["className"] + "." +
                                           method["name"].replace(prefix, "Resources/"))
        for i, row in enumerate(rows):
            original, canonical = methods[row.attrib["testId"]]
            require(names[i] == original, "backend method mismatch")
            names[i] = canonical
    else:
        index = read(Path(str(path) + ".inventory.json"))
        require(index["filter"] and index["executed"] == len(names) and
                sorted(index["tests"]) == sorted(names), "inventory mismatch")
    return names


def exact(run, platform, registry):
    expected = read(registry)
    all_names = sum(expected.values(), [])
    require((len(expected), len(all_names)) == COUNTS[platform] and
            len(set(all_names)) == len(all_names), "unexpected test baseline")
    files = inventory(run)
    require({f for f in files if f.lower().endswith(".trx")} == set(expected), "TRX set")
    indices = {f + ".inventory.json" for f in expected if not f.startswith("tunit/")}
    require({f for f in files if f.lower().endswith(".trx.inventory.json")} == indices, "inventory set")
    records = {}
    for name, tests in expected.items():
        path = run / name
        before = sha(path)
        observed = cases(path, name.startswith("tunit/"))
        require(sorted(tests) == sorted(observed) and sha(path) == before, "test set changed")
        records[name] = {"count": len(tests), "sha256": before}
    return {"id": run.name, "files": records}, expected


def current_run():
    tests = ROOT / "artifacts/tests"
    marker = tests / "latest-coverage.txt"
    for path in (tests.parent, tests, marker):
        passive(path)
    run_id = marker.read_text(encoding="utf-8-sig").strip()
    require(re.fullmatch("[a-f0-9]{12}", run_id), "invalid marker")
    return tests / run_id


def select(run, log):
    require(run == current_run(), "coverage is not from the current run")
    require(run.is_absolute() and run.resolve() == run and ";" not in str(run), "ambiguous results path")
    passive(log)
    evidence, expected = exact(run, "windows", ROOT / "scripts/test-cases/windows.json")
    selected = select_reports(run, evidence, expected, log=log)
    require(len(set(selected)) == 18 and all(";" not in str(p) for p in selected), "ambiguous coverage set")
    return selected


def summary(job, status, revision, run_id, attempt):
    require(job in JOBS and status in ("success", "failure", "cancelled"), "invalid result")
    require(re.fullmatch("[a-f0-9]{40}", revision) and re.fullmatch("[1-9][0-9]*", run_id)
            and re.fullmatch("[1-9][0-9]*", attempt), "missing workflow identity")
    return dict(job=job, status=status, revision=revision, run=int(run_id), attempt=int(attempt))


def report(job, status):
    data = summary(job, status, os.environ["GITHUB_SHA"], os.environ["GITHUB_RUN_ID"],
                   os.environ["GITHUB_RUN_ATTEMPT"])
    if status == "success" and job in ("windows", "windows-dd2", "linux"):
        platform = "linux" if job == "linux" else "windows"
        artifacts = ROOT / "artifacts"
        if platform == "windows":
            run = current_run()
            with (artifacts / "quality/new-files.csv").open(encoding="utf-8-sig", newline="") as stream:
                rows = list(csv.DictReader(stream))
            require(all(0 <= int(r["Covered"]) <= int(r["Lines"]) for r in rows), "invalid coverage counts")
            lines = sum(int(r["Lines"]) for r in rows)
            covered = sum(int(r["Covered"]) for r in rows)
            require(covered * 100 >= lines * 70, "insufficient coverage")
            data["coverage"] = dict(groups=18, files=len(rows), lines=lines, covered=covered)
        else:
            run = artifacts / "linux/tests"
        records, expected = exact(run, platform, ROOT / "scripts/test-cases" / (platform + ".json"))
        data["tests"] = {"passed": sum(map(len, expected.values())),
                         "groups": [dict(number=i, **records["files"][name])
                                    for i, name in enumerate(sorted(expected), 1)]}
    # Never upload raw TRX, HTML, build logs, absolute paths, runner names or exception text.
    output = Path(os.environ["RUNNER_TEMP"]) / "nma2-summary"
    output.mkdir()
    with (output / "checks.json").open("x", encoding="utf-8") as stream:
        json.dump(data, stream, sort_keys=True, indent=2)


def main(args):
    if len(args) == 3 and args[0] == "select":
        # Keep the native process boundary independent of the Windows console code page.
        print(json.dumps([str(p) for p in select(Path(args[1]), Path(args[2]))], ensure_ascii=True))
    elif len(args) == 3 and args[0] == "report":
        report(args[1], args[2])
    else:
        raise ValueError("expected select or report")


if __name__ == "__main__":
    try:
        main(sys.argv[1:])
    except Exception:
        traceback.print_exc()
        sys.exit(1)
