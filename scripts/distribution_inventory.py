"""Describe the final NMA2 archives. Read only, never run binaries in the distribution."""
import argparse
import hashlib
import json
import os
import re
import subprocess
import sys
import tempfile
import traceback
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
FEED = "https://api.nuget.org/v3/index.json"
ID = re.compile(r"[a-zA-Z0-9._+-]+")
CONTROL = re.compile(r"[\x00-\x1f\\:?*]")
REQUIRED = {"NMA2.deps.json", "BUILD-DATA.txt", "THIRD-PARTY-NOTICES.txt"}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(stream):
    return hashlib.file_digest(stream, "sha256").hexdigest()


def sha256(path):
    with path.open("rb") as stream:
        return digest(stream)


def save(path, data):
    with path.open("x", encoding="utf-8", newline="\n") as stream:
        json.dump(data, stream, indent=2, sort_keys=True, ensure_ascii=False)
        stream.write("\n")


def safe_name(name):
    require(not CONTROL.search(name) and all(s not in ("", ".", "..") for s in name.split("/")),
            "Invalid archive member name")
    return name


def entries_from_zip(path):
    files, metadata = {}, {}
    with zipfile.ZipFile(path) as source:
        for info in source.infolist():
            name = safe_name(info.filename)
            require(name not in files and info.external_attr >> 28 != 10, "Duplicate or linked ZIP entry")
            with source.open(info) as stream:
                files[name] = digest(stream)
            if name in REQUIRED:
                require(info.file_size <= 16 * 1024 * 1024, "Metadata too large")
                metadata[name] = source.read(info).decode("utf-8-sig")
    require(files, "Empty ZIP")
    return files, metadata


def image_files(path, runtime, expected):
    # This packer concatenates the pinned runtime and SquashFS. Check both parts
    # independently. The only symlink in AppDir is the desktop icon.
    pin = json.loads((ROOT / "data/LinuxInputs.json").read_text(encoding="utf-8-sig"))["runtime"]
    require(runtime.name == pin["name"] and sha256(runtime) == pin["sha256"], "Unexpected AppImage runtime")
    offset = runtime.stat().st_size
    with path.open("rb") as stream:
        require(hashlib.sha256(stream.read(offset)).hexdigest() == pin["sha256"] and stream.read(4) == b"hsqs",
                "Wrong AppImage prefix")
    files = {"runtime-x86_64": pin["sha256"]}
    prefix = "usr/lib/nma2/"
    with tempfile.TemporaryDirectory() as temp:
        dest = Path(temp) / "root"
        subprocess.run(["unsquashfs", "-no-progress", "-offset", str(offset),
                        "-d", str(dest), str(path)], check=True, timeout=180)
        for item in dest.rglob("*"):
            name = safe_name(item.relative_to(dest).as_posix())
            if item.is_symlink():
                target = os.readlink(item)
                require(name == ".DirIcon" and target == "io.github.v2029944_ui.NMA2.svg", "Unexpected AppImage link")
                files[name] = hashlib.sha256(target.encode()).hexdigest()
            elif item.is_file():
                require(name not in files, "Duplicate AppImage entry")
                files[name] = sha256(item)
            else:
                require(item.is_dir(), "Unexpected AppImage entry")
    require({k[len(prefix):]: v for k, v in files.items() if k.startswith(prefix)} == expected,
            "AppImage payload differs from ZIP")
    require({k for k in files if not k.startswith(prefix)} == {
        "runtime-x86_64", "AppRun", ".DirIcon", "io.github.v2029944_ui.NMA2.desktop", "io.github.v2029944_ui.NMA2.svg"
    }, "Unexpected AppImage layout")
    return files


def prop(name, value):
    return {"name": "nma2:" + name, "value": value}


def hashes(value):
    return [{"alg": "SHA-256", "content": value}]


def package(kind, name, version, role):
    require(ID.fullmatch(name) and ID.fullmatch(version), "Unexpected dependency identifier")
    ref = f"{kind}/{name}/{version}"
    result = {"type": "library", "bom-ref": ref, "name": name, "version": version,
              "properties": [prop("origin", kind), prop("role", role)]}
    if kind in ("cargo", "nuget"):
        result["purl"] = "pkg:" + ref.rsplit("/", 1)[0] + "@" + version.replace("+", "%2B")
    return result


def components(metadata, revision):
    require(set(metadata) == REQUIRED, "Required distribution metadata is missing")
    build = metadata["BUILD-DATA.txt"].splitlines()
    require(len(build) >= 5 and build[1] == "Source " + revision, "Archive source revision mismatch")
    require(re.fullmatch(r"\.NET SDK [0-9.]+", build[3]), "Missing SDK version")
    notices = metadata["THIRD-PARTY-NOTICES.txt"]
    deps = json.loads(metadata["NMA2.deps.json"])
    packages = {}
    for key, item in deps["libraries"].items():
        if item["type"] not in ("package", "runtimepack"):
            continue
        name, version = key.removeprefix("runtimepack.").split("/")
        entry = package("nuget", name, version, item["type"])
        require(f"https://www.nuget.org/packages/{name}/{version}" in notices, "NuGet notice is missing")
        packages[entry["bom-ref"]] = entry
    require(packages, "Missing NuGet distribution graph")
    rust = re.findall(r"^https://crates.io/crates/([\w.-]+)/([\w.+-]+)\s*$", notices, re.MULTILINE)
    require(rust, "Rust dependency notices missing")
    for name, version in rust:
        entry = package("cargo", name, version, "resolved for target, may include build dependencies")
        packages[entry["bom-ref"]] = entry
    smapi = re.search(r"SMAPI source https://github.com/Pathoschild/SMAPI/tree/([a-f0-9]{40})", notices)
    extractor = re.search(r"7-Zip ([0-9.]+) by Igor Pavlov", notices)
    require(smapi and extractor, "Third-party version or source revision missing")
    for entry in [package("source", "SMAPI", smapi[1], "toolkit"),
                  package("source", "7-Zip", extractor[1], "extractor")]:
        packages[entry["bom-ref"]] = entry
    return packages, build[3]


def make_bom(name, checksum, revision, files, packages, sdk):
    components_list = [packages[key] for key in sorted(packages)]
    if name.endswith(".AppImage"):
        components_list.append(package("source", "AppImage-type2-runtime", "20251108", "runtime"))
    for path in sorted(files):
        component = {"type": "file", "bom-ref": "file/" + path, "name": path, "hashes": hashes(files[path])}
        if path == ".DirIcon":
            component["properties"] = [prop("hash-content", "symlink-target")]
        components_list.append(component)
    return {
        "bomFormat": "CycloneDX", "specVersion": "1.6", "version": 1,
        "metadata": {
            "component": {"type": "application", "bom-ref": "distribution", "name": name,
                          "version": name.split("-")[1], "hashes": hashes(checksum)},
            "properties": [prop("revision", revision), prop("sdk", sdk), prop("generator", "distribution_inventory.py/1")],
        },
        "components": components_list,
    }


def manifest(directory):
    result = {}
    for line in (directory / "SHA256SUMS").read_text(encoding="utf-8-sig").splitlines():
        match = re.fullmatch(r"([0-9a-f]{64})  ([\w.-]+)", line)
        require(match and match[2] not in result, "Invalid or duplicate checksum entry")
        result[match[2]] = match[1]
    require(set(result) == {item.name for item in directory.iterdir() if item.name != "SHA256SUMS"},
            "Incomplete or stale checksum manifest")
    for name, checksum in result.items():
        path = directory / name
        require(not path.is_symlink() and path.is_file() and sha256(path) == checksum, "Incorrect archive checksum")
    return result


def inventory(directory, output, revision, runtime=None, *, dd2_preview=False):
    require(re.fullmatch("[a-f0-9]{40}", revision), "Expected full source revision")
    checks = manifest(directory)
    pattern = r"NMA2-([0-9]+\.[0-9]+\.[0-9]+)-"
    versions = {m[1] for name in checks if (m := re.match(pattern, name))}
    require(len(versions) == 1, "Expected a single release")
    stem = "NMA2-" + versions.pop() + "-"
    linux = stem + "linux-x64"
    if dd2_preview:
        require(runtime is None, "DD2 ZIP set requires Windows")
        stem += "dd2-preview-"
    expected = ({linux + ".zip", linux + ".AppImage"} if runtime else
                {stem + "win-x64-selfcontained.zip", stem + "win-x64-framework-dependent.zip",
                 stem + "symbols.zip", "BUILD-DATA.txt"})
    require(set(checks) == expected, "Wrong distribution members")
    receipt = None
    if not runtime:
        receipt_file = directory / "BUILD-DATA.txt"
        require(receipt_file.stat().st_size <= 16 * 1024 * 1024, "Build receipt is too large")
        # Disk text and zip entries may use different platform line endings.
        # Keep the original byte digests for both in the inventory.
        receipt = receipt_file.read_bytes().decode("utf-8-sig").replace("\r\n", "\n")
        if dd2_preview:
            require(receipt.splitlines()[0] == "NMA2 " + stem.split("-")[1] + " win-x64 (DD2 preview only)",
                    "Not a DD2 preview receipt")
    delivered = set()
    documents = {}
    for name in sorted(checks):
        if not name.endswith(".zip"):
            continue
        files, metadata = entries_from_zip(directory / name)
        if name.endswith("-symbols.zip"):
            require("NMA2.pdb" in files and all(p.endswith(".pdb") for p in files), "Unexpected symbols")
            packages, sdk = {}, "see matching application archive"
        else:
            require({"NMA2.dll", "licenses/SMAPI.txt", "LICENSE.md"}.issubset(files), "Missing application or notices")
            packages, sdk = components(metadata, revision)
            if not runtime:
                require(metadata["BUILD-DATA.txt"].replace("\r\n", "\n") == receipt,
                        f"Windows build receipt differs from {name}")
            if dd2_preview:
                deps = json.loads(metadata["NMA2.deps.json"])
                target = deps["runtimeTarget"]["name"]
                require(target.endswith("/win-x64"), "DD2 preview runtime mismatch")
                graph = deps["targets"][target]
                parent = None
                for assembly in ("NMA2", "NexusMods.Games.DragonsDogma2", "NexusMods.Games.REEngine"):
                    dll = assembly + ".dll"
                    matches = [key for key, node in graph.items() if dll in node.get("runtime", {})]
                    require(len(matches) == 1 and deps["libraries"][matches[0]]["type"] == "project"
                            and [p for p in files if p.split("/")[-1].lower() == dll.lower()] == [dll],
                            "Unexpected DD2 assembly")
                    if parent is not None:
                        require(assembly + "/" + graph[parent]["dependencies"][assembly] == matches[0],
                                "Wrong DD2 dependency")
                    parent = matches[0]
            delivered.update(packages)
            if not name.endswith("-framework-dependent.zip"):
                require(any(c["properties"][1]["value"] == "runtimepack" for c in packages.values()),
                        "Self-contained distribution does not declare its .NET runtime")
            if runtime:
                image = linux + ".AppImage"
                embedded = image_files(directory / image, runtime, files)
                documents[image] = make_bom(image, checks[image], revision, embedded, packages, sdk)
        documents[name] = make_bom(name, checks[name], revision, files, packages, sdk)
        if not runtime:
            documents[name]["metadata"]["properties"].append(
                prop("build-receipt-sha256", checks["BUILD-DATA.txt"]))
    require(manifest(directory) == checks, "Distribution changed during review")
    output.mkdir(parents=True, exist_ok=True)
    for name, report in documents.items():
        save(output / (name + ".cdx.json"), report)
        print(name, "components", len(report["components"]), checks[name])
    return delivered


def check_audit(report, project):
    require(report["version"] == 1 and report["sources"] == [FEED] and not report.get("problems"),
            "Missing source or incomplete NuGet audit")
    require(set(report["parameters"].split()) == {"--vulnerable", "--include-transitive"},
            "Unexpected audit scope")
    require(len(report["projects"]) == 1 and Path(report["projects"][0]["path"]).resolve() == project.resolve(),
            "Wrong project in NuGet audit")
    issues = []
    for framework in report["projects"][0].get("frameworks", []):
        for key in ("topLevelPackages", "transitivePackages"):
            for item in framework.get(key, []):
                pkg = package("nuget", item["id"], item["resolvedVersion"], key)
                require(item.get("vulnerabilities"), "Incomplete NuGet issue metadata")
                issues.append(pkg["bom-ref"])
    return sorted(set(issues))


def audit(project, output, revision, delivered):
    report = {"revision": revision, "source": FEED, "status": "incomplete", "mode": "all", "level": "low"}
    try:
        assets = json.loads((project.parent / "obj/project.assets.json").read_text(encoding="utf-8-sig"))
        restore = assets["project"]["restore"]
        require(Path(restore["projectPath"]).resolve() == project.resolve(), "Stale restore report")
        props = restore["restoreAuditProperties"]
        require(props["enableAudit"] == "true" and props["auditMode"] == "all" and props["auditLevel"] == "low",
                "Unexpected NuGet audit configuration")
        require(not any(item["code"].startswith("NU19") for item in assets.get("logs", [])),
                "NuGet returned audit diagnostics during restore")
        all_names = set()
        for key, value in assets["libraries"].items():
            if value["type"] == "package":
                name, version = key.split("/")
                all_names.add(package("nuget", name, version, "restore")["bom-ref"])
        require(all_names, "No NuGet dependencies found")
        report["restoreCount"] = len(all_names)
        report["restoredOutsideDistributionGraph"] = sorted(all_names - delivered)
        result = subprocess.run(["dotnet", "package", "list", "--project", str(project),
                                 "--vulnerable", "--include-transitive", "--no-restore",
                                 "--source", FEED, "--format", "json", "--output-version", "1"],
                                capture_output=True, timeout=240, check=True)
        require(not result.stderr.strip(), "Unexpected diagnostic on NuGet audit stderr")
        findings = check_audit(json.loads(result.stdout), project)
        report.update(status="findings" if findings else "completed", affectedPackages=findings)
        require(not findings, "NuGet audit found vulnerable packages. Review the dependency report.")
    finally:
        save(output / "nuget-audit.json", report)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("distribution", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("revision")
    parser.add_argument("--runtime", type=Path)
    parser.add_argument("--audit", action="store_true")
    parser.add_argument("--dd2-preview", action="store_true")
    args = parser.parse_args()
    delivered = inventory(args.distribution, args.output, args.revision, args.runtime, dd2_preview=args.dd2_preview)
    if args.audit:
        audit(ROOT / "src/NexusMods.App/NexusMods.App.csproj", args.output, args.revision, delivered)


if __name__ == "__main__":
    try:
        main()
    except Exception:
        traceback.print_exc(file=sys.stderr)
        sys.exit(1)
