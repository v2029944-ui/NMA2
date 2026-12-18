"""Prepare the pinned Linux extractor and produce Linux distributions, including executable modes."""

import argparse
import hashlib
import json
import os
import pathlib
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
import zipfile

Path = pathlib.Path
ROOT = Path(__file__).resolve().parent.parent
DESKTOP_ID = "io.github.v2029944_ui.NMA2"
NATIVE = "runtimes/linux-x64/native"
EXECUTABLES = {"nma2-app", "nma2-engine", f"{NATIVE}/7zz"}


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def checked_inputs(directory):
    pins = json.loads((ROOT / "data/LinuxInputs.json").read_text(encoding="utf-8-sig"))
    result = {}
    for key, item in pins.items():
        path = directory / item["name"]
        if digest(path) != item["sha256"]:
            raise ValueError(f"Input digest mismatch for {path.name}")
        result[key] = path
    return result


def extract_tool(archive, destination):
    destination.mkdir(parents=True, exist_ok=True)
    with tarfile.open(archive, "r:xz") as source:
        for name in ("7zz", "License.txt"):
            item = source.getmember(name)
            if not item.isfile() or not 0 < item.size <= 10 * 1024 * 1024:
                raise ValueError(f"Invalid extractor file {name}")
            with source.extractfile(item) as data, (destination / name).open("wb") as target:
                shutil.copyfileobj(data, target)
    (destination / "7zz").chmod(0o755)


def check_tree(root):
    required = EXECUTABLES | {
        "libnma2_match.so", "NMA2.dll", "NMA2.runtimeconfig.json", "NMA2.deps.json",
        "NexusMods.Localization.dll", "ru/NexusMods.Localization.resources.dll",
        f"{NATIVE}/License.txt", "LICENSE.md", "NOTICE", "THIRD-PARTY-NOTICES.txt",
        "BUILD-DATA.txt", "NMA2.svg",
    }
    files = {}
    for path in sorted(root.rglob("*")):
        if path.is_symlink():
            raise ValueError(f"Unexpected link {path}")
        if not path.is_file():
            continue
        name = path.relative_to(root).as_posix()
        if (name.startswith(("runtimes/win-", "runtimes/osx-")) or
                name.endswith((".pdb", ".exe", ".dpapi", ".keyring"))):
            raise ValueError(f"Unexpected file in clean Linux build: {name}")
        files[name] = path
    if required - files.keys():
        raise ValueError(f"Incomplete package: {sorted(required - files.keys())}")
    for name in EXECUTABLES | {"libnma2_match.so"}:
        with files[name].open("rb") as stream:
            header = stream.read(20)
        if header[:6] != b"\x7fELF\x02\x01" or header[18:20] != b"\x3e\x00":
            raise ValueError(f"Expected Linux x86-64 in {name}")
    return files


def make_zip(files, destination, epoch):
    stamp = time.gmtime(epoch)[:6]
    with zipfile.ZipFile(destination, "x", compression=zipfile.ZIP_DEFLATED) as archive:
        for name, path in files.items():
            entry = zipfile.ZipInfo(name, stamp)
            entry.create_system = 3
            entry.external_attr = (0o100755 if name in EXECUTABLES else 0o100644) << 16
            entry.compress_type = zipfile.ZIP_DEFLATED
            with path.open("rb") as source, archive.open(entry, "w") as target:
                shutil.copyfileobj(source, target)
    with zipfile.ZipFile(destination) as archive:
        if archive.testzip() or set(archive.namelist()) != set(files):
            raise ValueError("Linux archive validation failed")


def make_appimage(root, runtime, output, epoch, jobs):
    with tempfile.TemporaryDirectory(dir=output.parent) as temp:
        app = Path(temp) / "AppDir"
        prefix = app / "usr/lib/nma2"
        shutil.copytree(root, prefix)
        for path in prefix.rglob("*"):
            executable = path.relative_to(prefix).as_posix() in EXECUTABLES
            path.chmod(0o755 if path.is_dir() or executable else 0o644)
        desktop = (ROOT / "src/NexusMods.App/com.nexusmods.app.desktop").read_text(encoding="utf-8-sig")
        desktop = desktop.replace("${INSTALL_EXEC}", "nma2-app").replace("${INSTALL_TRYEXEC}", "nma2-app")
        (app / f"{DESKTOP_ID}.desktop").write_text(desktop, encoding="utf-8")
        shutil.copyfile(root / "NMA2.svg", app / f"{DESKTOP_ID}.svg")
        (app / ".DirIcon").symlink_to(f"{DESKTOP_ID}.svg")
        runner = app / "AppRun"
        runner.write_text('#!/bin/sh\nexport NMA_INSTALLATION_METHOD=AppImage\n'
                          'exec "$APPDIR/usr/lib/nma2/nma2-app" "$@"\n', encoding="utf-8")
        runner.chmod(0o755)
        # The pinned Type 2 runtime can extract zstd and zlib images, but not xz.
        # Keep --appimage-extract-and-run usable without a FUSE mount.
        squash = Path(temp) / "image.squashfs"
        environment = os.environ.copy()
        environment.pop("SOURCE_DATE_EPOCH", None)
        subprocess.run(["mksquashfs", str(app), str(squash), "-noappend", "-no-xattrs",
                        "-all-root", "-no-progress", "-comp", "zstd", "-processors", str(jobs),
                        "-mkfs-time", str(epoch), "-all-time", str(epoch)], check=True, env=environment)
        with output.open("xb") as target:
            for part in (runtime, squash):
                with part.open("rb") as source:
                    shutil.copyfileobj(source, target)
        output.chmod(0o755)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("inputs", type=Path)
    parser.add_argument("extractor", type=Path)
    parser.add_argument("--publish", type=Path)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--version")
    parser.add_argument("--jobs", type=int, default=2)
    args = parser.parse_args()
    tools = checked_inputs(args.inputs)
    if not args.publish:
        extract_tool(tools["sevenzip"], args.extractor)
        return
    epoch = int(os.environ["SOURCE_DATE_EPOCH"])
    files = check_tree(args.publish)
    for name in ("7zz", "License.txt"):
        if digest(files[f"{NATIVE}/{name}"]) != digest(args.extractor / name):
            raise ValueError(f"Wrong copy of {name} in published package")
    args.output.mkdir(parents=True, exist_ok=True)
    base = f"NMA2-{args.version}-linux-x64"
    packages = [args.output / f"{base}.zip"]
    make_zip(files, packages[0], epoch)
    if sys.platform.startswith("linux"):
        image = args.output / f"{base}.AppImage"
        make_appimage(args.publish, tools["runtime"], image, epoch, args.jobs)
        packages.append(image)
    sums = "".join(f"{digest(path)}  {path.name}\n" for path in packages)
    (args.output / "SHA256SUMS").write_text(sums, encoding="ascii", newline="\n")
    print(sums, end="")


if __name__ == "__main__":
    main()
