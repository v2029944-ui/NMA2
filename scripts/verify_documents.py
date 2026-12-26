"""Check the Windows debugger sources against the exact published Git revisions."""
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
import zlib


ROOT = Path(__file__).resolve().parents[1]
SMAPI = "extern/SMAPI"
TOOLKITS = ("src/SMAPI.Toolkit/", "src/SMAPI.Toolkit.CoreInterfaces/")
ALGORITHMS = {
    "ff1816ec-aa5e-4d10-87f7-6f4963833460": "sha1",
    "8829d00f-11b8-4213-878b-770e8597ac16": "sha256",
}
# Theme resources without compiled XAML sequence points.
RESOURCES = {
    "src/NexusMods.Themes.NexusFluentDark/Controls/Button.axaml",
    "src/NexusMods.Themes.NexusFluentDark/Controls/WindowNotificationManager.axaml",
    "src/NexusMods.Themes.NexusFluentDark/Resources/ControlThemes/StandardButton.axaml",
}


class VerificationError(ValueError):
    pass


def require(ok, reason):
    if not ok:
        raise VerificationError(reason)


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, "duplicate JSON key")
        result[key] = value
    return result


def expected_links(revision, subrevision):
    require(all(re.fullmatch("[a-f0-9]{40}", value) for value in (revision, subrevision)), "revision")
    return {
        "/_/*": f"https://raw.githubusercontent.com/v2029944-ui/NMA2/{revision}/*",
        "/_/extern/SMAPI/*": f"https://raw.githubusercontent.com/Pathoschild/SMAPI/{subrevision}/*",
    }


def document_path(name):
    require(name.startswith("/_/") and re.fullmatch(r"[\w.+=,/-]+", name), "document path")
    parts = name[3:].split("/")
    require(all(part and not part.endswith(".") for part in parts), "ambiguous path")
    return "/".join(parts)


def check_digest(data, algorithm, checksum):
    require(algorithm in ALGORITHMS.values(), "unsupported document checksum")
    require(hashlib.new(algorithm, data).hexdigest() == checksum, "document checksum mismatch")


def verify_source(name, algorithm, checksum, mappings, revision, subrevision, read_blob):
    path = document_path(name)
    expected = expected_links(revision, subrevision)
    require(mappings and all(expected.get(k) == v and k in expected for k, v in mappings.items()),
            "unexpected Source Link mapping")
    prefix = max((k[:-1] for k in mappings if name.startswith(k[:-1])), key=len, default="")
    nested = path.startswith(SMAPI + "/")
    require(prefix == ("/_/extern/SMAPI/" if nested else "/_/"), "incorrect Source Link root")
    relative = name[len(prefix):]
    require(relative.startswith(TOOLKITS if nested else "src/") and
            "obj" not in relative.casefold().split("/"), "source outside tracked roots")
    markup = relative.endswith((".axaml", ".xaml"))
    require((not nested and markup and algorithm == "sha1") or
            (relative.endswith(".cs") and algorithm == "sha256"), "unexpected source type")
    data = read_blob(nested, relative)
    require(b"\r" not in data, "carriage return in LF source")
    check_digest(data, algorithm, checksum)
    return data


def unpack(value):
    payload = base64.b64decode(value, validate=True)
    require(len(payload) >= 4, "short embedded source")
    size = int.from_bytes(payload[:4], "little", signed=True)
    require(0 <= size <= 64 * 1024 * 1024, "invalid embedded size")
    if not size:
        return payload[4:]
    stream = zlib.decompressobj(-zlib.MAX_WBITS)
    data = stream.decompress(payload[4:], size + 1)
    require(stream.eof and not stream.unused_data and not stream.unconsumed_tail and len(data) == size,
            "invalid embedded source")
    return data


def git(root, *args, payload=None):
    return subprocess.run(["git", "--no-replace-objects", *args], cwd=root, input=payload,
                          capture_output=True, check=True).stdout


def inventory(root, revision):
    require(git(root, "rev-parse", "--show-prefix").strip() == b"", "unexpected repository root")
    require(git(root, "rev-parse", "HEAD").strip().decode() == revision, "unexpected HEAD")
    entries = {}
    for item in git(root, "ls-tree", "-rz", revision).split(b"\0"):
        if item:
            header, name = item.split(b"\t", 1)
            mode, kind, oid = header.decode().split()
            entries[name.decode()] = (mode, kind, oid)
    return entries


def blobs(root, entries, paths):
    # Read the objects themselves, without checkout filters or newline conversion.
    ordered = sorted(paths)
    request = b"".join((entries[p][2] + "\n").encode() for p in ordered)
    data = git(root, "cat-file", "--batch", payload=request)
    pos = 0
    result = {}
    for path in ordered:
        mode, kind, oid = entries[path]
        end = data.index(b"\n", pos)
        actual, type_name, length = data[pos:end].decode().split()
        require(mode in {"100644", "100755"} and kind == type_name == "blob" and actual == oid,
                "unexpected source object")
        pos = end + 1
        content = data[pos:pos + int(length)]
        pos += len(content)
        require(len(content) == int(length) and data[pos:pos + 1] == b"\n", "truncated Git object")
        pos += 1
        require(b"\r" not in content and (root / path).read_bytes() == content, "checkout differs from Git")
        result[path] = content
    require(pos == len(data), "extra Git output")
    return result


def project_symbols(folder):
    deps = json.loads((folder / "NMA2.deps.json").read_bytes(), object_pairs_hook=unique)
    symbols = set()
    for target in deps["targets"].values():
        for key, package in target.items():
            if deps["libraries"][key]["type"] != "project":
                continue
            for name in package.get("runtime", {}):
                if re.fullmatch(r"(NMA2|NexusMods\.[\w.-]+)\.dll", name):
                    symbols.add(name[:-4] + ".pdb")
    require({"NMA2.pdb", "NexusMods.App.UI.pdb"} <= symbols, "missing project assemblies")
    return symbols


def read_packages():
    artifacts = ROOT / "artifacts"
    symbols = project_symbols(artifacts / "ci")
    require(symbols == project_symbols(artifacts / "ci-framework-dependent"), "project inventory mismatch")
    archive, = (artifacts / "packages").glob("*-symbols.zip")
    reader = Path(__file__).with_name("Read-Nma2Documents.ps1")
    proc = subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-File", reader, archive],
                          cwd=ROOT, capture_output=True, check=True)
    packages = [json.loads(line, object_pairs_hook=unique) for line in proc.stdout.splitlines()]
    require(len(packages) == len(symbols) and {p["symbol"] for p in packages} == symbols,
            "incomplete or duplicate symbols")
    return packages


def verify_package(package, revision, pin, sources):
    link = json.loads(base64.b64decode(package["link"], validate=True), object_pairs_hook=unique)
    expected = expected_links(revision, pin)
    require(link == {"documents": expected}, "unexpected Source Link map")
    project = package["symbol"][:-4]
    if project == "NMA2":
        project = "NexusMods.App"
    generated_root = f"src/{project}/obj/Release/net10.0/"
    seen = set()
    tracked = set()
    generated = embedded = 0

    def read_blob(nested, relative):
        path = f"{SMAPI}/{relative}" if nested else relative
        require(path in sources, "unknown Git source")
        return sources[path]

    for doc in package["documents"]:
        name = doc["name"]
        path = document_path(name)
        require(path not in seen, "duplicate document")
        seen.add(path)
        algorithm = ALGORITHMS[doc["algorithm"]]
        checksum = doc["checksum"]
        content = None
        if doc["embedded"] is not None:
            content = unpack(doc["embedded"])
            check_digest(content, algorithm, checksum)
            embedded += 1

        if path in sources:
            data = verify_source(name, algorithm, checksum, link["documents"], revision, pin, read_blob)
            require(content is None or content == data, "embedded source differs from Git")
            tracked.add(path)
        else:
            require(path.startswith(generated_root) and path.endswith(".cs") and content is not None,
                    "untracked document without verified generated source")
            generated += 1

    require(seen, "empty document table")
    return tracked, generated, embedded


def main():
    revision = os.environ["GITHUB_SHA"]
    require(re.fullmatch("[0-9a-f]{40}", revision), "invalid build revision")
    main_tree = inventory(ROOT, revision)
    pin = ET.fromstring(git(ROOT, "show", revision + ":Directory.Build.props")).findtext(
        "./PropertyGroup/Nma2SmapiRevision")
    expected_links(revision, pin)
    require(main_tree[SMAPI] == ("160000", "commit", pin), "SMAPI gitlink mismatch")
    nested_tree = inventory(ROOT / SMAPI, pin)
    markup = {p for p in main_tree if p.startswith("src/NexusMods.") and p.endswith((".axaml", ".xaml"))}
    csharp = {p for p in main_tree if p.startswith("src/") and p.endswith(".cs")}
    nested = {p for p in nested_tree if p.startswith(TOOLKITS) and p.endswith(".cs")}
    require(csharp and markup and nested, "empty source group")
    sources = blobs(ROOT, main_tree, csharp | markup)
    toolkit = blobs(ROOT / SMAPI, nested_tree, nested)
    toolkit = {f"{SMAPI}/{p}": data for p, data in toolkit.items()}
    sources.update(toolkit)

    packages = read_packages()
    observed = set()
    generated = embedded = 0
    for package in packages:
        paths, g, e = verify_package(package, revision, pin, sources)
        observed.update(paths)
        generated += g
        embedded += e
    require(markup - observed == RESOURCES, "unexpected XAML document inventory")
    require(toolkit.keys() <= observed, "missing SMAPI document")
    require(observed & csharp and generated, "missing C# documents")
    print(f"Checked {len(packages)} symbol pairs, {len(observed)} Git sources, "
          f"{generated} generated documents and {embedded} embedded sources.")


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        # Do not include document paths, archive contents or external command output in CI.
        reason = exc.args[0] if type(exc) is VerificationError and exc.args else type(exc).__name__
        print(f"Windows document verification failed: {reason}", file=sys.stderr)
        sys.exit(1)
