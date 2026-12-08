import fs from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const destination = process.argv[2];
if (!destination) throw new Error('Pass a fresh output directory.');

const output = path.resolve(destination);
const runtime = 'GGNetwork/Assets/Scripts/GGNetwork/HTTPDNS/Runtime';
await fs.mkdir(output);
await fs.mkdir(path.join(output, 'Runtime'));
const files = [
    ['Packaging/httpdns-package.json', 'package.json'],
    ['Packaging/README-httpdns.md', 'README.md'],
    ['Packaging/GGFramework.GGNetwork.HttpDns.asmdef', 'Runtime/GGFramework.GGNetwork.HttpDns.asmdef'],
    [runtime + '/HttpDnsResolver.cs', 'Runtime/HttpDnsResolver.cs'],
    [runtime + '/RawHttpDnsProvider.cs', 'Runtime/RawHttpDnsProvider.cs']
];
for (const [source, target] of files) {
    for (const suffix of ['', '.meta']) {
        await fs.copyFile(path.join(root, source + suffix), path.join(output, target + suffix));
    }
}
await fs.copyFile(path.join(root, runtime + '.meta'), path.join(output, 'Runtime.meta'));
