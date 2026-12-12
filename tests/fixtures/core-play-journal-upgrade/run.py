#!/usr/bin/env python3
"""Focused source-overlay cross-version journal probe; no project-reference builds."""
import argparse
import hashlib
import json
import os
import shutil
from pathlib import Path
import subprocess
import xml.etree.ElementTree as ET
import zipfile

HERE = Path(__file__).resolve().parent
WRITERS = ('61694002', '3c52d74')


def run(args, **kw):
    return subprocess.run([str(x) for x in args], check=True, **kw)


def git(repo, *args):
    return subprocess.check_output(['git', '-C', str(repo), *args], env={**os.environ, 'GIT_NO_LAZY_FETCH': '1'})


def read_blobs(repo, names, fallback=None):
    process = subprocess.run(['git', '-C', str(repo), 'cat-file', '--batch'],
                             input=('\n'.join(names) + '\n').encode(), stdout=subprocess.PIPE,
                             check=True, env={**os.environ, 'GIT_NO_LAZY_FETCH': '1'})
    data, offset, result, missing = process.stdout, 0, {}, []
    for name in names:
        end = data.index(b'\n', offset)
        header = data[offset:end].split()
        if len(header) == 2 and header[1] == b'missing':
            missing.append(name)
            offset = end + 1
            continue
        if len(header) != 3 or header[1] != b'blob':
            raise RuntimeError('Required retained blob unavailable: ' + name)
        size = int(header[2])
        result[name] = data[end + 1:end + 1 + size]
        offset = end + 2 + size
    if missing:
        if fallback is None or fallback == repo:
            raise RuntimeError('Required retained blobs unavailable: ' + ', '.join(missing))
        result.update(read_blobs(fallback, missing))
    return result


def build(repo, revision, references, destination, catalog, retained_repo):
    destination.mkdir(parents=True, exist_ok=True)
    tree = 'HEAD' if revision == 'WORKTREE' else revision
    folders = ('Chummer.Application/Session', 'Chummer.Infrastructure/Files')
    entries = git(repo, 'ls-tree', '-r', '--format=%(objectname) %(path)', tree, *folders).decode().splitlines()
    blobs = dict(line.split(' ', 1)[::-1] for line in entries)
    files = list(blobs)
    if revision == 'WORKTREE':
        files = sorted(set(files) | {str(p.relative_to(repo)) for folder in folders for p in (repo / folder).glob('*.cs')})
    selected = [p for p in files if (p.startswith('Chummer.Application/Session/') and
        (Path(p).name.startswith('DurableSessionPlayService') or Path(p).name.startswith('SessionPlay')) and
        Path(p).name != 'SessionPlayWorkspaceAuthoritySource.cs') or Path(p).name in (
        'SessionPlayEncoding.cs', 'SessionPlayReducer.cs', 'WorkspaceSessionPlayAuthorityResolver.cs',
        'FileSessionLedgerStore.cs', 'FileSessionLedgerStore.ConditionTransfer.cs',
        'FileSessionLedgerStore.Focus7490.cs', 'FileSessionLedgerStore.NaturalRecovery.cs', 'FileSessionReplicaStore.cs')]
    missing = [p for p in selected if revision != 'WORKTREE' or not (repo / p).is_file()]
    retained = read_blobs(repo, [blobs[p] for p in missing], retained_repo) if missing else {}
    project = ET.Element('Project', Sdk='Microsoft.NET.Sdk')
    props = ET.SubElement(project, 'PropertyGroup')
    for key, value in dict(TargetFramework='net10.0', OutputType='Exe', ImplicitUsings='enable', Nullable='enable',
                           AssemblyName='Chummer.FeatureSlice.Tests', EnableDefaultCompileItems='false',
                           EnableNETAnalyzers='false', UseSharedCompilation='false', BuildInParallel='false',
                           NoWarn='CS0436;CS0618;CS8632;CS9124').items():
        ET.SubElement(props, key).text = value
    ET.SubElement(props, 'DefineConstants').text = 'CORE_PLAY_JOURNAL_UPGRADE'
    items = ET.SubElement(project, 'ItemGroup')
    ET.SubElement(items, 'Compile', Include=str(HERE / 'Program.cs'))
    provenance = {'revision': git(repo, 'rev-parse', tree).decode().strip(), 'worktree': revision == 'WORKTREE',
                  'harnessSha256': hashlib.sha256((HERE / 'Program.cs').read_bytes()).hexdigest(),
                  'sources': {}, 'references': {}, 'sharedCatalog': catalog}
    for path in selected:
        local = repo / path
        data = local.read_bytes() if revision == 'WORKTREE' and local.is_file() else retained[blobs[path]]
        target = destination / 'source' / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
        ET.SubElement(items, 'Compile', Include=str(target))
        provenance['sources'][path] = {'sha256': hashlib.sha256(data).hexdigest()}
        if revision != 'WORKTREE':
            provenance['sources'][path]['gitBlob'] = blobs[path]
    for dll in sorted(references.glob('*.dll')):
        item = ET.SubElement(items, 'Reference', Include=dll.stem)
        ET.SubElement(item, 'HintPath').text = str(dll)
        provenance['references'][dll.name] = hashlib.sha256(dll.read_bytes()).hexdigest()
    ET.ElementTree(project).write(destination / 'Probe.csproj')
    (destination / 'NuGet.Config').write_text('<configuration><packageSources><clear /></packageSources></configuration>')
    (destination / 'provenance.json').write_text(json.dumps(provenance, indent=2) + '\n')
    run(['dotnet', 'build', destination / 'Probe.csproj', '--nologo', '-v:q', '-m:1'], stdout=open(destination / 'build.log', 'w'), stderr=subprocess.STDOUT)
    return destination / 'bin/Debug/net10.0/Chummer.FeatureSlice.Tests.dll'


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source-repo', type=Path, required=True)
    parser.add_argument('--references', type=Path, required=True)
    parser.add_argument('--candidate', default='HEAD')
    parser.add_argument('--candidate-repo', type=Path, help='Defaults to --source-repo; WORKTREE includes uncommitted repair files.')
    parser.add_argument('--work', type=Path, required=True)
    parser.add_argument('--build-only', action='store_true')
    parser.add_argument('--regenerate-fixtures', action='store_true', help='Ignore the retained archive and create old journals again.')
    args = parser.parse_args()
    args.work = args.work.resolve()
    args.references = args.references.resolve()
    args.source_repo = args.source_repo.resolve()
    args.candidate_repo = (args.candidate_repo or args.source_repo).resolve()
    args.work.mkdir(parents=True, exist_ok=True)
    scratch = args.work / 'scratch'
    scratch.mkdir(exist_ok=True)
    os.environ['TMPDIR'] = str(scratch)
    # Existing finalization test support locates canonical catalogs above its binary.
    catalog = args.work / 'Chummer'
    if not catalog.exists():
        catalog.symlink_to(args.source_repo / 'Chummer', target_is_directory=True)
    binaries = {}
    catalog_hashes = {p.name: hashlib.sha256(p.read_bytes()).hexdigest()
                      for p in sorted((args.source_repo / 'Chummer/data').glob('*.xml'))}
    if not catalog_hashes:
        raise RuntimeError('The retained source repository must contain Chummer/data XML catalogs.')
    for rev in WRITERS:
        print('Building source overlay', rev, flush=True)
        binaries[rev] = build(args.source_repo, rev, args.references, args.work / rev, catalog_hashes, args.source_repo)
    print('Building candidate', args.candidate, flush=True)
    candidate = build(args.candidate_repo, args.candidate, args.references, args.work / 'candidate', catalog_hashes, args.source_repo)
    if args.build_only:
        return
    archive_path = HERE / 'retained-fixtures.zip'
    if archive_path.exists() and not args.regenerate_fixtures:
        expected_hash = (HERE / 'retained-fixtures.sha256').read_text().split()[0]
        if hashlib.sha256(archive_path.read_bytes()).hexdigest() != expected_hash:
            raise RuntimeError('Retained fixture archive checksum mismatch')
        with zipfile.ZipFile(archive_path) as archive:
            for entry in archive.infolist():
                path = Path(entry.filename)
                if path.is_absolute() or '..' in path.parts or len(path.parts) < 3 or path.parts[0] not in WRITERS:
                    raise RuntimeError('Invalid retained fixture archive path: ' + entry.filename)
                case_root = args.work / 'fixtures' / Path(*path.parts[:2])
                if not case_root.exists():
                    # Extract this entire case once; existing generated cases remain immutable.
                    for member in archive.infolist():
                        if member.filename.startswith('/'.join(path.parts[:2]) + '/'):
                            relative = Path(member.filename)
                            if '..' in relative.parts or relative.is_absolute():
                                raise RuntimeError('Invalid retained fixture member')
                            target = args.work / 'fixtures' / relative
                            target.parent.mkdir(parents=True, exist_ok=True)
                            target.write_bytes(archive.read(member))
    results = []

    def retain_manifest(root, build_root):
        manifest_path = root / 'fixture-manifest.json'
        if manifest_path.exists():
            manifest = json.loads(manifest_path.read_text())
            actual_paths = {str(p.relative_to(root)) for p in root.rglob('*')
                            if p.is_file() and p != manifest_path}
            if actual_paths != set(manifest['files']):
                raise RuntimeError('Retained fixture file set changed: ' + str(root))
            for path, digest in manifest['files'].items():
                if hashlib.sha256((root / path).read_bytes()).hexdigest() != digest:
                    raise RuntimeError('Retained fixture changed: ' + str(root / path))
            return
        shutil.copyfile(build_root / 'provenance.json', root / 'writer-provenance.json')
        manifest = {'files': {str(p.relative_to(root)): hashlib.sha256(p.read_bytes()).hexdigest()
                              for p in sorted(root.rglob('*')) if p.is_file()}}
        manifest_path.write_text(json.dumps(manifest, indent=2) + '\n')

    def prepare(root, kind):
        # A failed generator run may have only an origin/failed intent. Retain its
        # costly finalized input, but never treat that partial journal as a fixture.
        if not (root / 'expected.json').exists() and (root / 'session-play-v1').exists():
            shutil.rmtree(root / 'session-play-v1')
        if kind == 'edge' and not (root / 'workspace').exists():
            first = args.work / 'fixtures' / WRITERS[0] / 'edge' / 'workspace'
            if first.exists() and first != root / 'workspace':
                shutil.copytree(first, root / 'workspace')

    def execute(binary, mode, root, kind, source, label):
        log = args.work / (label + '.log')
        with log.open('w') as stream:
            result = subprocess.run(['dotnet', str(binary), mode, str(root), kind, str(source), str(args.work)],
                                    stdout=stream, stderr=subprocess.STDOUT)
        results.append({'case': label, 'passed': result.returncode == 0, 'log': str(log)})
        print(('PASS ' if result.returncode == 0 else 'FAIL ') + label, flush=True)
        return result.returncode == 0

    for revision in WRITERS:
        for kind in ('note', 'edge'):
            root = args.work / 'fixtures' / revision / kind
            prepare(root, kind)
            if not (root / 'expected.json').exists():
                if not execute(binaries[revision], 'create', root, kind, args.work / revision / 'source', revision + '-' + kind + '-create'):
                    continue
            retain_manifest(root, args.work / revision)
            execute(binaries[revision], 'verify', root, kind, args.work / revision / 'source', revision + '-' + kind + '-same-version')
            for attempt in range(2):
                execute(candidate, 'verify', root, kind, args.work / 'candidate/source', revision + '-' + kind + '-successor-' + str(attempt))
    for kind in ('note', 'edge'):
        root = args.work / 'fixtures' / 'fresh-candidate' / kind
        prepare(root, kind)
        if not (root / 'expected.json').exists():
            if not execute(candidate, 'create', root, kind, args.work / 'candidate/source', 'fresh-' + kind + '-create'):
                continue
        retain_manifest(root, args.work / 'candidate')
        execute(candidate, 'verify', root, kind, args.work / 'candidate/source', 'fresh-' + kind + '-verify')
    (args.work / 'results.json').write_text(json.dumps(results, indent=2) + '\n')
    raise SystemExit(0 if all(r['passed'] for r in results) else 1)


if __name__ == '__main__':
    main()
