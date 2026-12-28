"""Build an isolated acceptance Player from local UPM archives on Windows."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tarfile

HERE = Path(__file__).resolve().parent
PACKAGE = 'com.gonglei.ggframework.ggnetwork.transport'


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def build(editor, output, archive, stage):
    project = output / ('clean-host' if stage == 'clean' else 'migration')
    assets = project / 'Assets'
    report = output / stage
    report.mkdir()
    if stage in ('clean', 'baseline'):
        (assets / 'Editor').mkdir(parents=True)
        (project / 'Packages').mkdir()
        (project / 'ProjectSettings').mkdir()
        (project / 'ProjectSettings/ProjectVersion.txt').write_text('m_EditorVersion: ' + editor.parents[1].name + '\n')
        shutil.copy(HERE / 'TransportAcceptance.cs', assets)
        shutil.copy(HERE / 'TransportAcceptanceEditor.cs', assets / 'Editor')
    with tarfile.open(archive) as tar:
        manifest = json.load(tar.extractfile('package/package.json'))
    if manifest['name'] != PACKAGE:
        raise ValueError('Unexpected package')
    local = output / archive.name
    if not local.exists():
        shutil.copyfile(archive, local)
    if digest(local) != digest(archive):
        raise ValueError('Archive changed')
    source = 'file:../../' + local.name
    (project / 'Packages/manifest.json').write_text(json.dumps({'dependencies': {PACKAGE: source}}))
    print('Building', report, manifest['version'], flush=True)
    args = [editor, '-batchmode', '-nographics', '-job-worker-count', '2', '-buildTarget', 'Win64',
            '-projectPath', project, '-logFile', report/'editor.log', '-quit', '-executeMethod',
            'TransportAcceptanceEditor.Build', '--transport-stage', stage, '--transport-version', manifest['version'],
            '--transport-output', report/'player', '--transport-report', report/'build.txt']
    subprocess.run(args, cwd=project, check=True, timeout=1800, creationflags=subprocess.CREATE_NO_WINDOW)
    lock = project / 'Packages/packages-lock.json'
    resolved = read(lock)['dependencies']
    if (len(resolved) != 2 or resolved[PACKAGE]['source'] != 'local-tarball'
            or resolved[PACKAGE]['version'] != source
            or resolved[PACKAGE]['dependencies'] != manifest['dependencies']
            or resolved['com.unity.modules.unitywebrequest']['version'] != '1.0.0'
            or not (report/'build.txt').read_text(encoding='utf-8-sig').startswith('result=PASS')):
        raise ValueError('Unexpected build or dependency lock')
    shutil.copy(lock, report)
    receipt = dict(version=manifest['version'], archive=digest(archive), lock=digest(lock),
                   runtime=digest(report/'player/TransportAcceptance_Data/Managed/GGFramework.GGNetwork.Runtime.dll'))
    (report/'receipt.json').write_text(json.dumps(receipt, indent=2))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('editor', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('candidate', type=Path)
    parser.add_argument('--previous', type=Path)
    args = parser.parse_args()
    dest = args.output.resolve()
    dest.mkdir(parents=True)
    if args.previous:
        for stage in ('baseline', 'upgrade', 'rollback'):
            build(args.editor.resolve(), dest,
                  (args.candidate if stage == 'upgrade' else args.previous).resolve(), stage)
        if read(dest/'baseline/receipt.json')['lock'] != read(dest/'rollback/receipt.json')['lock']:
            raise ValueError('Rollback lock mismatch')
    else:
        build(args.editor.resolve(), dest, args.candidate.resolve(), 'clean')
