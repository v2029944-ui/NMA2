"""Stage only verified distributions for artifact upload. Never stage a working directory."""
import os
from pathlib import Path
import re
import shutil
import sys
import traceback
import zipfile

from ci_coverage import passive, read, require, sha
from distribution_inventory import manifest, safe_name

ROOT = Path(__file__).resolve().parents[1]
DENIED = {"oauth.client", "updates.json", "nexus.dpapi", "nuget.config", "credentials",
          "agents.md", "handoff.md", "team.md", "progress.md", "appsettings.development.json"}
PRIVATE = re.compile(rb"(?i)(?:[a-z]:[\\/]users[\\/]|/(?:users|home)/[^/\s]+/|"
                     rb"-----BEGIN [A-Z ]*PRIVATE KEY|github_pat_|gh[pousr]_[a-z0-9]{32,}|"
                     rb"(?:password|api[_-]?key|client[_-]?secret)\s*[:=]\s*[a-z0-9_-]{12,})")


def inspect_zip(path):
    with zipfile.ZipFile(path) as archive:
        for item in archive.infolist():
            name = safe_name(item.filename).lower()
            parts = name.split("/")
            require(not any(p.startswith(".") or p in {"obj", "cache", "node_modules", "profiles",
                        "testresults", "artifacts", "secrets", "logs", "saves", "mods"} for p in parts)
                    and not (len(parts) > 1 and parts[0] == "nma2") and parts[-1] not in DENIED
                    and not name.endswith((".key", ".pem", ".pfx", ".p12", ".log", ".dmp", ".trx",
                                           ".sqlite", ".db", ".bak", ".tmp", ".env", ".dpapi")),
                    "unexpected private or temporary entry")
            if name.endswith((".txt", ".json", ".xml", ".config", ".md", ".cmd", ".sh", ".ps1")):
                require(item.file_size <= 32 * 1024 * 1024 and not PRIVATE.search(archive.read(item).replace(
                        b"https://www.nexusmods.com/users/myaccount?tab=api", b"")),
                        "unsafe distribution text")


def stage(job, revision, packages, inventories, dest):
    require(job in ("windows", "windows-dd2", "linux") and re.fullmatch("[0-9a-f]{40}", revision),
            "bad job identity")
    passive(packages)
    passive(inventories)
    for path in packages.iterdir():
        passive(path)
        require(path.is_file(), "expected regular package")
    checks = manifest(packages)
    versions = {m[1] for n in checks if (m := re.fullmatch(r"NMA2-([0-9]+\.[0-9]+\.[0-9]+)-.*", n))}
    require(len(versions) == 1, "package versions")
    stem = "NMA2-" + versions.pop() + ("-dd2-preview-" if job == "windows-dd2" else "-")
    if job == "linux":
        expected = {stem + "linux-x64.zip", stem + "linux-x64.AppImage"}
    else:
        expected = {stem + "win-x64-selfcontained.zip", stem + "win-x64-framework-dependent.zip",
                    stem + "symbols.zip", "BUILD-DATA.txt"}
    require(expected == set(checks), "wrong job package list")
    audit = read(inventories / "nuget-audit.json")
    require(audit["revision"] == revision and audit["status"] == "completed" and
            audit["affectedPackages"] == [] and audit["mode"] == "all" and audit["level"] == "low",
            "missing clean package audit")
    for name, digest in checks.items():
        if name == "BUILD-DATA.txt":
            require(not PRIVATE.search((packages / name).read_bytes()), "unsafe receipt")
            continue
        if name.endswith(".zip"):
            inspect_zip(packages / name)
        record = read(inventories / (name + ".cdx.json"))["metadata"]
        app = record["component"]
        require(app["name"] == name and app["hashes"] == [{"alg": "SHA-256", "content": digest}],
                "package differs from inventory")
        properties = {p["name"]: p["value"] for p in record["properties"]}
        require(properties["nma2:revision"] == revision, "stale inventory")
        if job != "linux":
            require(properties["nma2:build-receipt-sha256"] == checks["BUILD-DATA.txt"], "stale receipt")
    dest.mkdir()
    for name, digest in sorted(checks.items()):
        shutil.copyfile(packages / name, dest / name)
        require(sha(dest / name) == digest, "package changed during staging")
    with (dest / "SHA256SUMS").open("x", encoding="ascii", newline="\n") as stream:
        for name in sorted(checks):
            stream.write(checks[name] + "  " + name + "\n")
    require(manifest(dest) == checks, "staged checksum mismatch")


def smoke_windows(directory, checks, preview):
    """Use new portable profiles and verify the archive bytes after each self-test."""
    import ctypes
    import subprocess
    import tempfile

    require(os.name == "nt" and os.environ.get("RUNNER_OS") == "Windows", "native Windows required")
    kernel = ctypes.windll.kernel32
    kernel.SetErrorMode(kernel.GetErrorMode() | 0x8003)
    for kind, existing in (("selfcontained", False), ("framework-dependent", False), ("selfcontained", True)):
        name, = [key for key in checks if key.endswith("-win-x64-" + kind + ".zip")]
        path = directory / name
        require(sha(path) == checks[name], "changed package")
        with tempfile.TemporaryDirectory(dir=os.environ["RUNNER_TEMP"]) as temp:
            root = Path(temp)
            app = root / "app"
            with zipfile.ZipFile(path) as source:
                members = [safe_name(item.filename) for item in source.infolist()]
                require(len(set(p.casefold() for p in members)) == len(members), "ambiguous Windows paths")
                require({"NMA2.exe", "NMA2.dll", "NMA2.deps.json", "NMA2.runtimeconfig.json",
                         "nma2-engine.exe", "nma2_match.dll", "libSkiaSharp.dll"} <= set(members),
                        "missing runtime files")
                require(("coreclr.dll" in members) == (kind == "selfcontained") and
                        ("NexusMods.Games.DragonsDogma2.dll" in members) == preview, "wrong build")
                source.extractall(app)
            files = {p: sha(app / p) for p in members}
            profile = app / "NMA2"
            require(not profile.exists(), "profile in distribution")
            marker = profile / "synthetic-marker"
            if existing:
                profile.mkdir()
                marker.write_bytes(b"no-touch")
            env = {k: v for k, v in os.environ.items() if k.upper() in {
                "PATH", "SYSTEMROOT", "WINDIR", "COMSPEC", "PATHEXT", "PROCESSOR_ARCHITECTURE",
                "DOTNET_ROOT", "PROGRAMFILES", "PROGRAMFILES(X86)", "PROGRAMDATA"}}
            for key in ("USERPROFILE", "HOME", "LOCALAPPDATA", "APPDATA", "TEMP"):
                (root / key).mkdir()
                env[key] = str(root / key)
            env.update(TMP=env["TEMP"], NMA2_PORTABLE="1", DOTNET_CLI_TELEMETRY_OPTOUT="1")
            process = subprocess.run([app / "NMA2.exe", "--self-test"], cwd=app, env=env, timeout=120,
                                     capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)
            require(process.returncode == (2 if existing else 0) and profile.is_dir(),
                    f"portable self-test failed ({kind}, existing={existing}, exit={process.returncode})")
            if existing:
                require(list(profile.iterdir()) == [marker] and marker.read_bytes() == b"no-touch",
                        "existing synthetic profile changed")
            require(all(sha(app / p) == h for p, h in files.items()), "distributed files changed")


if __name__ == "__main__":
    try:
        flavor, = sys.argv[1:]
        base = ROOT / "artifacts"
        outputs = base / ("linux" if flavor == "linux" else "quality")
        source = outputs if flavor == "linux" else base
        staged = Path(os.environ["RUNNER_TEMP"]) / "nma2-packages"
        stage(flavor, os.environ["GITHUB_SHA"], source / "packages", outputs / "components", staged)
        approved = manifest(staged)
        if flavor != "linux":
            smoke_windows(staged, approved, flavor == "windows-dd2")
        require(manifest(staged) == approved, "package set changed after verification")
    except Exception:
        traceback.print_exc()
        sys.exit(1)
