import fs from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const outputArgument = process.argv[2];
if (!outputArgument) throw new Error('Pass a fresh output directory.');

const output = path.resolve(outputArgument);
const staging = path.join(output, 'package');
const http = 'GGNetwork/Assets/Scripts/GGNetwork/HTTP';
await fs.mkdir(output);
await fs.mkdir(staging);

const map = [
    ['Packaging/CHANGELOG-transport.md', 'CHANGELOG.md'],
    ['Packaging/CHANGELOG-transport.md.meta', 'CHANGELOG.md.meta'],
    ['Packaging/transport-package.json', 'package.json'],
    ['Packaging/transport-package.json.meta', 'package.json.meta'],
    ['Packaging/README-transport.md', 'README.md'],
    ['Packaging/README-transport.md.meta', 'README.md.meta'],
    ['Packaging/GGFramework.GGNetwork.Runtime.asmdef', 'Runtime/GGFramework.GGNetwork.Runtime.asmdef'],
    ['Packaging/GGFramework.GGNetwork.Runtime.asmdef.meta', 'Runtime/GGFramework.GGNetwork.Runtime.asmdef.meta'],
    [http + '.meta', 'Runtime.meta'],
    [http + '/Raw.meta', 'Runtime/Raw.meta'],
    [http + '/HttpRequestDriver.cs', 'Runtime/HttpRequestDriver.cs'],
    [http + '/HttpRequestDriver.cs.meta', 'Runtime/HttpRequestDriver.cs.meta']
];
for (const entry of await fs.readdir(path.join(root, http, 'Raw'), { withFileTypes: true })) {
    if (entry.isFile() && /\.cs(?:\.meta)?$/.test(entry.name))
        map.push([http + '/Raw/' + entry.name, 'Runtime/Raw/' + entry.name]);
}

const files = [];
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
map.sort((a, b) => a[1] < b[1] ? -1 : a[1] > b[1] ? 1 : 0);
for (const [source, destination] of map) {
    const bytes = await fs.readFile(path.join(root, source));
    const target = path.join(staging, destination);
    await fs.mkdir(path.dirname(target), { recursive: true });
    await fs.writeFile(target, bytes, { flag: 'wx' });
    files.push({ source, path: destination, bytes: bytes.length, sha256: sha256(bytes) });
}

const pkg = JSON.parse(await fs.readFile(path.join(staging, 'package.json'), 'utf8'));
const archive = pkg.name + '-' + pkg.version + '.tgz';
execFileSync('tar', ['-czf', path.join(output, archive), '-C', output, 'package'], { windowsHide: true });

const git = (...args) => execFileSync('git', args, { cwd: root, encoding: 'utf8' }).trim();
const receipt = {
    schemaVersion: 1,
    sourceRepository: git('remote', 'get-url', 'origin'),
    baseCommit: git('rev-parse', 'HEAD'),
    sourceCommitIsComplete: git('status', '--porcelain') === '',
    unpublished: true,
    version: pkg.version,
    files,
    sourceManifestSha256: sha256(files.map(row => row.path + ' ' + row.sha256).join('\n')),
    archive,
    archiveSha256: sha256(await fs.readFile(path.join(output, archive)))
};
await fs.writeFile(path.join(output, 'source-receipt.json'), JSON.stringify(receipt, null, 2) + '\n', { flag: 'wx' });
console.log(JSON.stringify({ archive, files: files.length, sha256: receipt.archiveSha256 }));
