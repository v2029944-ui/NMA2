"""Deterministic synthetic cases for the packaged, read-only worker."""
import argparse
from contextlib import contextmanager
import hashlib
from io import BytesIO
import json
import os
from pathlib import Path
import random
import stat
import struct
import subprocess
import sys
import tempfile
import time
import traceback
import zipfile

MEMORY = 512 * 1024 * 1024
SEED = 0x4E4D4132


@contextmanager
def limit_child(pid):
    # The worker blocks on stdin until the limit is attached. Never run it
    # unbounded if attaching failed, including when nested jobs are disabled.
    if sys.platform == "linux":
        import resource
        resource.prlimit(pid, resource.RLIMIT_AS, (MEMORY, MEMORY))
        resource.prlimit(pid, resource.RLIMIT_CPU, (5, 5))
        resource.prlimit(pid, resource.RLIMIT_CORE, (0, 0))
        yield
        return
    if sys.platform != "win32" or struct.calcsize("P") != 8:
        raise RuntimeError("Use the x64 Windows or Linux test host")
    import ctypes
    from ctypes import wintypes as w

    class Basic(ctypes.Structure):
        _fields_ = [("process_time", ctypes.c_int64), ("job_time", ctypes.c_int64),
                    ("flags", w.DWORD), ("min_ws", ctypes.c_size_t), ("max_ws", ctypes.c_size_t),
                    ("processes", w.DWORD), ("affinity", ctypes.c_size_t),
                    ("priority", w.DWORD), ("scheduling", w.DWORD)]

    class Limits(ctypes.Structure):
        _fields_ = [("basic", Basic), ("io", ctypes.c_uint64 * 6), ("process", ctypes.c_size_t),
                    ("memory", ctypes.c_size_t), ("peaks", ctypes.c_size_t * 2)]

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    for name, result, args in [
        ("CreateJobObjectW", w.HANDLE, [w.LPVOID, w.LPCWSTR]),
        ("OpenProcess", w.HANDLE, [w.DWORD, w.BOOL, w.DWORD]),
        ("CloseHandle", w.BOOL, [w.HANDLE]),
        ("SetInformationJobObject", w.BOOL, [w.HANDLE, w.INT, w.LPVOID, w.DWORD]),
        ("AssignProcessToJobObject", w.BOOL, [w.HANDLE, w.HANDLE]),
    ]:
        fn = getattr(kernel, name)
        fn.argtypes, fn.restype = args, result

    def checked(handle):
        if not handle:
            raise ctypes.WinError(ctypes.get_last_error())
        return handle

    job = checked(kernel.CreateJobObjectW(None, None))
    try:
        info = Limits()
        info.basic.flags = 0x2000 | 0x0200 | 0x0002
        info.basic.process_time = 5 * 10_000_000
        info.memory = MEMORY
        checked(kernel.SetInformationJobObject(job, 9, ctypes.byref(info), ctypes.sizeof(info)))
        target = checked(kernel.OpenProcess(0x0101, False, pid))
        try:
            checked(kernel.AssignProcessToJobObject(job, target))
        finally:
            kernel.CloseHandle(target)
        yield
    finally:
        kernel.CloseHandle(job)


def build(entries):
    data = BytesIO()
    with zipfile.ZipFile(data, "w") as archive:
        for name, content in entries:
            item = zipfile.ZipInfo(name, date_time=(2020, 1, 1, 0, 0, 0))
            # ZipInfo converts backslashes to slashes on Windows. Exercise the raw spelling.
            item.filename = item.orig_filename = name
            item.create_system = 3
            item.external_attr = (stat.S_IFDIR if name.endswith("/") else stat.S_IFREG) << 16
            archive.writestr(item, content, compress_type=zipfile.ZIP_DEFLATED)
    encoded = data.getvalue()
    for name, _ in entries:
        require(name.encode("utf-8") in encoded, "ZIP changed the generated path bytes")
    return encoded


def corpus(rounds):
    valid = build([("Data/", b""), ("Data/Снег/音.txt", b"abc")])
    yield "localized", valid, None
    yield "empty", build([]), "empty"
    yield "truncated", valid[:-12], "invalidZip"
    yield "file-first", build([("data", b"a"), ("DATA/", b"")]), "fileAsDirectory"
    yield "dir-first", build([("DATA/", b""), ("data", b"a")]), "fileAsDirectory"
    yield "hidden", build([("data/", b"payload"), ("ok", b"x")]), "badData"
    yield "nfc", build([("Caf\u00e9", b"1"), ("CAFE\u0301", b"2")]), "repeatedName"
    yield "ancestor", build([("one", b"1"), ("one/two", b"2")]), "fileAsDirectory"
    yield "manifest", build([("mod/manifest.json", b'{"UniqueID":')]), "uncheckedManifest"
    damaged = bytearray(valid)
    struct.pack_into("<I", damaged, len(damaged) - 10, 33 * 1024 * 1024)
    yield "directory-limit", bytes(damaged), "limit"
    states = random.Random(SEED)
    for index in range(rounds):
        name = "".join(states.choices("abcxyzАбв漢字012", k=states.randint(1, 35)))
        component = states.choice(["../", "C:/", "/", "aux/", "LPT1.txt/", "con/", "x:stream/",
                                   "trailing./", "dir /", "\u202e/", "bad\\..\\", "foo//"])
        yield f"path-{index}", build([(component + name, states.randbytes(24))]), "unsafePath"
        yield f"valid-{index}", build([("data/" + name, states.randbytes(97))]), None


def require(ok, message):
    if not ok:
        raise AssertionError(message)


def run_one(worker, folder, data, expected, timeout):
    archive = folder / "sample.zip"
    archive.write_bytes(data)
    request = json.dumps({"version": 1, "paths": [str(archive)]}).encode()
    with subprocess.Popen([worker], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          stderr=subprocess.PIPE, cwd=folder,
                          creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)) as proc:
        try:
            with limit_child(proc.pid):
                output, errors = proc.communicate(request, timeout=timeout)
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.wait()
    require(proc.returncode == 0, f"worker exited with {proc.returncode}")
    require(errors.splitlines() == [b"progress 0", b"progress 1"], "unexpected progress")
    require(list(folder.iterdir()) == [archive] and archive.read_bytes() == data, "input changed")
    result = json.loads(output)
    require(result["version"] == 1 and len(result["packages"]) == 1, "wrong response")
    counts = {"errors": 0, "conflicts": 0, "dependencies": 0, "duplicates": 0}
    findings = result["findings"]
    if expected is None:
        package = result["packages"][0]
        require(not findings and package["files"] == 1, "ordinary file rejected")
        require(package["fingerprint"] == hashlib.sha256(data).hexdigest(), "wrong fingerprint")
    else:
        warning = expected == "uncheckedManifest"
        counts["dependencies" if warning else "errors"] = 1
        require(len(findings) == 1 and findings[0]["code"] == expected and
                findings[0]["kind"] == ("dependency" if warning else "error") and
                findings[0]["sources"] == [0], f"expected {expected}, found {findings!r}")
    require(result["totals"] == counts, "totals inconsistent")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("worker", type=Path)
    parser.add_argument("--extended", action="store_true")
    parser.add_argument("--results", type=Path, required=True)
    args = parser.parse_args()
    worker = args.worker.resolve(strict=True)
    require(worker.is_file(), "missing worker")
    if sys.platform == "win32":
        import ctypes
        kernel = ctypes.WinDLL("kernel32")
        kernel.SetErrorMode(kernel.GetErrorMode() | 0x8003)
    args.results.mkdir(parents=True, exist_ok=True)
    start = time.monotonic()
    limit = 900 if args.extended else 120
    count = 0
    with tempfile.TemporaryDirectory(prefix="nma2-corpus-") as tmp:
        for name, data, expected in corpus(2048 if args.extended else 12):
            try:
                remaining = limit - (time.monotonic() - start)
                require(remaining > 0, "suite deadline exceeded")
                run_one(worker, Path(tmp), data, expected, min(10, remaining))
            except Exception as exc:
                # A single case, no private archive and no whole generated corpus.
                digest = hashlib.sha256(data).hexdigest()
                (args.results / (digest + ".zip")).write_bytes(data)
                raise RuntimeError(f"case {name}, seed {SEED}, input {digest}") from exc
            count += 1
    require(count == (4106 if args.extended else 34), "incomplete test set")
    summary = {"cases": count, "seed": SEED, "memory_limit": MEMORY, "deadline": limit,
               "worker_sha256": hashlib.sha256(worker.read_bytes()).hexdigest()}
    print(json.dumps(summary))
    (args.results / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    try:
        main()
    except Exception:
        traceback.print_exc()
        sys.exit(1)
