"""Offline checks for the storage, Nx and build packages and generated SQL."""
import argparse
import base64
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import traceback
import xml.etree.ElementTree as ET
import zipfile
from contextlib import contextmanager
from pathlib import Path

from distribution_inventory import FEED, ROOT, digest, require, safe_name, sha256

PINS = Path(__file__).with_name("dependency_pins.json")
APP = ROOT / "src/NexusMods.App/NexusMods.App.csproj"
SYMBOLS = ROOT / "tools/Nma2.Symbols/Nma2.Symbols.csproj"
TOOL_FILES = {
    "NexusMods.MnemonicDB.SourceGenerator": "analyzers/dotnet/cs/NexusMods.MnemonicDB.SourceGenerator.dll",
    "Fody": "netstandardtask/Mono.Cecil.dll",
    "Microsoft.CodeAnalysis.Common": "lib/net7.0/Microsoft.CodeAnalysis.dll",
    "Microsoft.CodeAnalysis.CSharp": "lib/net7.0/Microsoft.CodeAnalysis.CSharp.dll",
}
MULTILINE = {
    "FileHashesQueries.sql", "LoadoutQueries.sql", "SortOrder/SortOrderQueries.sql",
    "Synchronizer/Synchronizer.sql", "Undo/AmbientQueries.sql", "Cyberpunk2077/SortOrder/RedMod/RedModQueries.sql",
}


def windows_long_name(path):
    # GetLongPathNameW expands 8.3 components without resolving link targets.
    import ctypes
    from ctypes import wintypes

    expand = ctypes.WinDLL("kernel32", use_last_error=True).GetLongPathNameW
    expand.argtypes = (wintypes.LPCWSTR, wintypes.LPWSTR, wintypes.DWORD)
    expand.restype = wintypes.DWORD
    output = ctypes.create_unicode_buffer(32768)
    length = expand(str(path), output, len(output))
    require(0 < length < len(output), f"Cannot expand file name: {path.name}")
    return Path(output.value)


def regular(path):
    error = f"Missing or linked file: {path.name}"
    require(path.is_file(), error)
    absolute = path.absolute()
    resolved = path.resolve(strict=True)
    if os.name == "nt" and absolute != resolved:
        # The runner's TEMP can contain a short account directory name. Only
        # accept the same spelling after expansion, never a redirected path.
        import stat
        require(".." not in absolute.parts and all(
            not item.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT
            for item in (absolute, *absolute.parents)
        ), error)
        absolute = windows_long_name(absolute)
    require(resolved == absolute, error)
    return path


def load(path):
    return json.loads(regular(path).read_text(encoding="utf-8-sig"))


@contextmanager
def verified_archive(path, pin):
    with regular(path).open("rb") as stream:
        before = os.fstat(stream.fileno())
        raw = base64.b64encode(hashlib.file_digest(stream, "sha512").digest()).decode()
        require(raw == pin["archiveHash"], f"Archive SHA-512 mismatch for {pin['package']}")
        stream.seek(0)
        yield stream
        after = regular(path).stat()
        require(os.path.samestat(before, after) and before.st_mtime_ns == after.st_mtime_ns and
                before.st_size == after.st_size, f"Archive changed during review: {pin['package']}")


def check_package(cache, entry, pin, tool_hashes=None):
    key = pin["package"]
    require(entry["path"] == key.lower() and entry["sha512"] == pin["contentHash"],
            f"Wrong restore path or content hash for {key}")
    folder = cache / entry["path"]
    path = folder / (entry["path"].replace("/", ".") + ".nupkg")
    sidecar = path.name + ".sha512"
    expected = {".nupkg.metadata", sidecar}
    with verified_archive(path, pin) as source, zipfile.ZipFile(source) as archive:
        # Check the trusted archive pin before either mutable sidecar.
        metadata = load(folder / ".nupkg.metadata")
        require(metadata["source"] == FEED and metadata["contentHash"] == pin["contentHash"] and
                regular(folder / sidecar).read_text(encoding="utf-8-sig").strip() == pin["archiveHash"],
                f"Wrong cache metadata for {key}")
        for member in archive.infolist():
            name = safe_name(member.filename)
            if name in ("[Content_Types].xml", "_rels/.rels") or name.startswith("package/services/metadata/"):
                continue
            if name.lower().endswith(".nuspec"):
                # NuGet stores the root nuspec under the lower-case ID, including on Linux.
                name = name.lower()
                spec = ET.fromstring(archive.read(member)).find("{*}metadata")
                repo = spec.find("{*}repository")
                revision = repo.get("commit") if repo is not None else None
                url = (repo.get("url") if repo is not None else None) or spec.findtext("{*}projectUrl")
                license_text = spec.findtext("{*}license") or spec.findtext("{*}licenseUrl")
                require((url, revision, license_text) == (pin["repository"], pin["revision"], pin["license"]),
                        f"Wrong source or license metadata for {key}")
            require(name not in expected, f"Duplicate archive member for {key}")
            expected.add(name)
            with archive.open(member) as stream:
                checksum = digest(stream)
            require(checksum == sha256(regular(folder / name)), f"Changed cached file for {key}: {name}")
            if tool_hashes is not None and name == TOOL_FILES.get(key.split("/")[0]):
                tool_hashes[Path(name).name] = checksum
    files = {p.relative_to(folder).as_posix() for p in folder.rglob("*") if p.is_file()}
    require(set(entry["files"]) == expected and files == expected | {path.name},
            f"Unexpected restore inventory for {key}")
    return len(expected) - 2


def restore(project, pins):
    assets = load(project.parent / "obj/project.assets.json")
    settings = assets["project"]["restore"]
    source = Path(settings["projectPath"])
    cache = Path(settings["packagesPath"])
    require(source.is_absolute() and source.resolve(strict=True) == project.resolve(strict=True) and
            cache.is_absolute(), "Wrong project or relative path in restore report")
    names = {key.split("/")[0].lower() for key in pins}
    entries = {key: item for key, item in assets["libraries"].items()
               if item["type"] == "package" and key.split("/")[0].lower() in names}
    require(set(entries) == set(pins), f"Unexpected package versions in {project.name}")
    # The SQL generator brings its own Roslyn packages. Central versions for
    # direct references are not necessarily the versions NuGet selected here.
    generator = next(key for key in pins if key.startswith("NexusMods.MnemonicDB.SourceGenerator/"))
    compiler = next(key for key in pins if key.startswith("Microsoft.CodeAnalysis.CSharp/"))
    require(assets["targets"], "Empty restore graph")
    for target in assets["targets"].values():
        require(target[generator]["dependencies"]["Microsoft.CodeAnalysis.CSharp"] == compiler.split("/")[1] and
                target[compiler]["dependencies"]["Microsoft.CodeAnalysis.Common"] == f"[{compiler.split('/')[1]}]",
                "Unexpected generator dependency graph")
    return cache.resolve(strict=True), entries


def generate(tool, folder, queries):
    folder.mkdir()
    manifest = folder / "inputs"
    output = folder / "generated"
    with manifest.open("x", encoding="utf-8") as stream:
        for relative, content in queries:
            path = folder / relative
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content)
            print(path, file=stream)
    subprocess.run(["dotnet", str(tool), "--sql", str(manifest), str(output)], cwd=folder, check=True,
                   timeout=120, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
    return {p.relative_to(output).as_posix(): regular(p).read_bytes() for p in output.rglob("*") if p.is_file()}


def stage_tool(destination, tool_hashes):
    # Use a private copy. Check the actual inputs against the archive streams,
    # not against a second read of the expanded cache just before execution.
    require(tool_hashes.keys() == {Path(v).name for v in TOOL_FILES.values()}, "Missing tool dependency")
    folder = SYMBOLS.parent / "bin/Release/net10.0"
    files = dict(tool_hashes)
    for suffix in (".dll", ".runtimeconfig.json", ".deps.json"):
        name = "Nma2.Symbols" + suffix
        files[name] = sha256(regular(folder / name))
    destination.mkdir()
    for name, checksum in files.items():
        target = destination / name
        shutil.copyfile(regular(folder / name), target)
        require(sha256(regular(target)) == checksum, f"Wrong tool dependency {name}")
    return destination / "Nma2.Symbols.dll"


def check_sql(cache, pins, app_entries, tool_hashes):
    subset = {key: pin for key, pin in pins.items() if key.split("/")[0] in {*TOOL_FILES, "Weave"}}
    tool_cache, entries = restore(SYMBOLS, subset)
    require(cache == tool_cache, "Tool and app used different package caches")
    for key, item in entries.items():
        require(item == app_entries[key], f"Different app and tool restore for {key}")

    queries = [(p.relative_to(project), regular(p).read_bytes()) for project in sorted((ROOT / "src").glob("NexusMods.*"))
               for p in sorted(project.rglob("*.sql")) if not {"bin", "obj"}.intersection(p.relative_to(project).parts)]
    require(MULTILINE <= {p.as_posix() for p, data in queries if b"\n" in data}, "Missing multiline SQL input")
    queries.append((Path("NoNewline.sql"), b"-- namespace: Nma2.NoNewline"))
    expected = {relative.as_posix() + ".g.cs" for relative, _ in queries}
    require(len(expected) == len(queries), "Colliding project-relative query paths")
    with tempfile.TemporaryDirectory() as temp:
        tool = stage_tool(Path(temp) / "tool", tool_hashes)
        first = generate(tool, Path(temp) / "a", queries)
        second = generate(tool, Path(temp) / "longer directory without git", reversed(queries))
        require(first.keys() == expected and first == second, "SQL generation depends on the root or order")
        toggled = [(path, data.replace(b"\r\n", b"\n") if b"\r\n" in data else data.replace(b"\n", b"\r\n"))
                   for path, data in queries]
        third = generate(tool, Path(temp) / "line endings", toggled)
        require(third.keys() == expected, "SQL output names changed with line endings")
        for relative, source in queries:
            name = relative.as_posix() + ".g.cs"
            data = first[name]
            require(data and (data != third[name]) == (b"\n" in source) and
                    data.replace(b"\r\n", b"\n") == third[name].replace(b"\r\n", b"\n"),
                    f"Unexpected SQL line ending behaviour in {name}")
            print(name, hashlib.sha256(data).hexdigest(), hashlib.sha256(third[name]).hexdigest())


def main():
    options = argparse.ArgumentParser()
    mode = options.add_mutually_exclusive_group()
    mode.add_argument("--archives", type=Path, help="Check only the pinned archives in a flat package feed")
    mode.add_argument("--sql", action="store_true", help="Also exercise the Release build of Nma2.Symbols")
    args = options.parse_args()
    rows = load(PINS)
    pins = {row["package"]: row for row in rows}
    require(len(pins) == len(rows) == 15, "Missing or duplicate dependency pin")
    versions = {v.get("Include"): v.get("Version") for v in ET.parse(ROOT / "Directory.Packages.props").iter("PackageVersion")}
    for key in pins:
        name, version = safe_name(key).split("/")
        if name not in {"DuckDB.NativeBinaries", "NexusMods.HyperDuck", "RocksDB", "Weave", "Microsoft.CodeAnalysis.Common"}:
            direct = "4.8.0" if name == "Microsoft.CodeAnalysis.CSharp" else version
            require(versions.get(name) == direct, f"Wrong central version for {name}")
    if args.archives:
        for key, pin in pins.items():
            with verified_archive(args.archives / (key.lower().replace("/", ".") + ".nupkg"), pin):
                print(key, "archive verified")
        return
    cache, entries = restore(APP, pins)
    tool_hashes = {}
    count = sum(check_package(cache, entries[key], pin, tool_hashes) for key, pin in pins.items())
    print(len(pins), "pinned packages and", count, "cached archive members verified")
    if args.sql:
        check_sql(cache, pins, entries, tool_hashes)


if __name__ == "__main__":
    try:
        main()
    except Exception:
        traceback.print_exc()
        sys.exit(1)
