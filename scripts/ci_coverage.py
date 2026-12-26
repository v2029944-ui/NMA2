"""Validate a Windows VSTest run and stage only its TRX-linked Coverlet artifacts."""
import datetime as dt
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import uuid
import xml.etree.ElementTree as ET

NS = '{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}'
URI = 'datacollector://microsoft/CoverletCodeCoverage/1.0'
XML = 'coverage.cobertura.xml'


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def sha(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def unique(items):
    obj = dict(items)
    require(len(obj) == len(items), 'duplicate JSON key')
    return obj


def read(path):
    return json.loads(path.read_bytes(), object_pairs_hook=unique)


def passive(path):
    s = path.lstat()
    require(not stat.S_ISLNK(s.st_mode) and not getattr(s, 'st_file_attributes', 0)
            & stat.FILE_ATTRIBUTE_REPARSE_POINT, 'link or junction')
    if not stat.S_ISDIR(s.st_mode):
        require(stat.S_ISREG(s.st_mode) and s.st_nlink == 1, 'non-regular or linked file')


def inventory(run):
    for parent in [run, *run.parents]:
        passive(parent)
    files = set()
    def fail(error):
        raise error
    for root, dirs, names in os.walk(run, onerror=fail):
        for name in dirs + names:
            item = Path(root) / name
            passive(item)
            if name in names:
                files.add(item.relative_to(run).as_posix())
    return files


def parse(path):
    data = path.read_bytes()
    require(b'\0' not in data and b'<!DOCTYPE' not in data and b'<!ENTITY' not in data, 'unsafe XML')
    return ET.fromstring(data)


def one(root, query):
    found = root.findall('/'.join(NS + name for name in query.split('/')))
    require(len(found) == 1, 'expected one ' + query)
    return found[0]


def component(name):
    require(name and not name.endswith((' ', '.')) and not re.search(r'[<>:"/\\|?*\x00-\x1f]', name)
            and not os.path.isabs(name) and not Path(name).is_reserved(), 'unsafe path component')
    return name


def timestamp(value):
    instant = dt.datetime.fromisoformat(value)
    require(instant.tzinfo is not None, 'time zone missing')
    return instant.timestamp()


def links(run, log, groups):
    """VSTest logs the original GUID attachment, while the TRX records its deployment copy."""
    # TUnit and PowerShell append OEM text to the UTF-8 VSTest output.
    # Never transcode paths. Decode each evidence block strictly.
    raw = log.read_bytes().removeprefix(b'\xef\xbb\xbf').splitlines()
    lines = [line.decode('utf-8', 'surrogateescape') for line in raw]
    links_by_name = {}
    require(sum(line.strip().lower().endswith(XML) for line in lines) == len(groups), 'stray log attachment')
    for i, line in enumerate(lines):
        if not line.startswith('Results File: '):
            continue
        for evidence in raw[i:i+6]:
            evidence.decode('utf-8')
        name = Path(line[14:]).name
        if name not in groups:
            require(not name.endswith('.trx') or name.startswith('backend-'), 'unknown TRX in build log')
            continue
        require(line[14:] == str(run / name) and name not in links_by_name, 'foreign or repeated run')
        require(i + 5 < len(lines) and lines[i+1] == lines[i+3] == ''
                and lines[i+2].startswith('Passed!') and lines[i+4] == 'Attachments:', 'unbound result')
        path = Path(lines[i+5].strip())
        require(path.parent.parent == run and path.name == XML and
                str(path) == lines[i+5].strip(), 'foreign attachment')
        links_by_name[name] = path.parent.name
    require(links_by_name.keys() == groups and len(set(links_by_name.values())) == len(groups),
            'incomplete or reused attachment')
    return links_by_name


def trx(run, name, record, expected):
    f = run / name
    require(sha(f) == record['sha256'], 'TRX changed ' + name)
    root = parse(f)
    require(root.tag == NS+'TestRun', 'TRX root')
    summary = one(root, 'ResultSummary')
    require(summary.get('outcome') == 'Completed', 'TRX incomplete')
    results = one(root, 'Results').findall(NS+'UnitTestResult')
    names = [x.attrib['testName'] for x in results]
    require(names and sorted(names) == sorted(expected) and len(names) == record['count']
            and all(x.get('outcome') == 'Passed' for x in results), 'result mismatch ' + name)
    dep = component(one(root, 'TestSettings/Deployment').attrib['runDeploymentRoot'])
    collector = one(summary, 'CollectorDataEntries/Collector')
    require(collector.get('uri') == URI, 'wrong collector')
    agent = component(collector.attrib['agentName'])
    require(all(x.get('computerName', agent) == agent for x in results), 'wrong agent')
    href = one(collector, 'UriAttachments/UriAttachment/A').attrib['href']
    require(href in (agent+'\\'+XML, agent+'/'+XML), 'foreign TRX attachment')
    times = one(root, 'Times')
    start, end = [timestamp(times.attrib[k]) for k in ('start', 'finish')]
    require(start <= end, 'invalid interval')
    return f'{dep}/In/{agent}/{XML}', start, end


def validate_xml(path, start, end):
    root = parse(path)
    if 'branches-valid' in root.attrib or 'branches-covered' in root.attrib:
        valid, hits = int(root.attrib['branches-valid']), int(root.attrib['branches-covered'])
        branch_rate = float(root.attrib['branch-rate'])
        require(0 <= hits <= valid and 0 <= branch_rate <= 1 and
                (not valid or abs(branch_rate - hits / valid) < 0.000101), 'branch counts')
    require(root.tag == 'coverage' and int(start) <= int(root.attrib['timestamp']) <= end,
            'invalid or stale coverage')
    classes = root.findall('packages/package/classes/class')
    require(classes and len(root.findall('packages')) == 1, 'missing classes')
    total = covered = 0
    for cls in classes:
        filename = cls.attrib['filename'].replace('\\', '/')
        require(filename and '..' not in filename.split('/') and not re.match(r'^[A-Za-z]:|^//', filename),
                'unexpected source path')
        for line in cls.findall('lines/line'):
            hits = int(line.attrib['hits'])
            require(int(line.attrib['number']) > 0 and hits >= 0, 'invalid line')
            total += 1
            covered += hits > 0
    require(total > 0 and total == int(root.attrib['lines-valid']) and covered == int(root.attrib['lines-covered']),
            f'line counts {covered}/{total} disagree with document')
    rate = float(root.attrib['line-rate'])
    require(0 <= rate <= 1 and abs(rate - covered / total) < 0.000101, 'line rate mismatch')


def _select(run, exact, expected, log):
    require(re.fullmatch('[a-f0-9]{12}', run.name) and run.name == exact['id'], 'wrong run ID')
    groups = {name for name in expected if not name.startswith('tunit/')}
    require(all(n in groups or n in ('tunit/backend-1.trx','tunit/backend-2.trx') for n in expected),
            'unknown test runner')
    require(len(groups) == 18 and all(re.fullmatch(r'[\w.-]+\.trx', n) for n in groups), 'expected 18 VSTest groups')
    require(set(exact['files']) == set(expected), 'wrong exact inventory')
    names = sum(expected.values(), [])
    require(len(set(names)) == len(names), 'duplicate test name')
    files = inventory(run)
    if log is not None:
        require(log.is_file(), 'missing build log')
    require({n for n in files if n.lower().endswith('.trx')} == set(expected), 'foreign or missing TRX')
    bound = links(run, log, groups) if log is not None else {}
    require(all(n in expected or n.endswith('.xml') or
                (n.endswith('.inventory.json') and n[:-15] in groups) for n in files),
            'unrecognized file in results')
    xmls = {n for n in files if n.lower().endswith('.xml')}
    originals = {}
    for n in xmls:
        parts = n.split('/')
        if len(parts) == 2:
            require(parts[1] == XML and str(uuid.UUID(parts[0])) == parts[0], 'bad GUID path')
            originals[parts[0]] = run/n
    require(len(originals) == 18 and len(xmls) == 36, 'expected 18 attachment pairs')
    hashes = {key: sha(path) for key, path in originals.items()}
    selected, used = [], set()
    for name in sorted(groups):
        rel, start, end = trx(run, name, exact['files'][name], expected[name])
        require(rel in xmls, 'missing or shared deployment copy ' + name)
        xmls.remove(rel)
        copy = run/rel
        validate_xml(copy, start, end)
        digest = sha(copy)
        matches = [k for k, path in originals.items() if hashes[k] == digest and
                   start <= path.stat().st_mtime <= end and (not bound or bound[name] == k)]
        require(len(matches) == 1 and matches[0] not in used and start <= copy.stat().st_mtime <= end,
                'unproven attachment ' + name)
        used.add(matches[0])
        selected.append(copy)
    require(used == set(originals), 'unclaimed report')
    return selected


def select_reports(run, exact, expected, *, log=None):
    try:
        return _select(run, exact, expected, log)
    except (OSError, ET.ParseError, KeyError, TypeError, OverflowError) as exc:
        raise ValueError('invalid evidence') from exc
