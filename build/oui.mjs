// Makes src/Nexus.Engine.Monitoring/oui.txt.gz, the names of device makers, from the public lists of the IEEE.
// The IEEE asserts no copyright in these lists and does not limit their distribution. Its site refuses automatic downloads,
// so take the four files from there with a browser, or unchanged from the source package "ieee-data" of Debian.
// Usage: node build/oui.mjs <folder with oui.csv, mam.csv, oui36.csv and iab.csv>
import { readFileSync, writeFileSync } from 'node:fs';
import { gzipSync } from 'node:zlib';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const folder = process.argv[2];
if (!folder) { console.error('Which folder?'); process.exit(1); }
function* rows(text) {
  let row = [], cell = '', quoted = false;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (quoted) { if (c !== '"') cell += c; else if (text[i + 1] === '"') { cell += '"'; i++; } else quoted = false; }
    else if (c === '"') quoted = true;
    else if (c === ',') { row.push(cell); cell = ''; }
    else if (c === '\n') { row.push(cell); yield row; row = []; cell = ''; }
    else if (c !== '\r') cell += c;
  }
  if (cell || row.length) { row.push(cell); yield row; }
}
const names = new Map();
for (const [file, digits, least] of [['oui.csv', 6, 30000], ['mam.csv', 7, 4000], ['oui36.csv', 9, 5000], ['iab.csv', 9, 3000]]) {
  let n = 0;
  for (const [, id, name] of rows(readFileSync(join(folder, file), 'utf8'))) {
    if (!id || id.length !== digits || !/^[0-9A-F]+$/.test(id)) continue;
    n++;
    const clean = name.replace(/\s+/g, ' ').trim();
    // These say nothing about the maker: hidden on request, or a block that is shared out in one of the other lists.
    if (clean && clean !== 'Private' && clean !== 'IEEE Registration Authority') names.set(id, clean);
  }
  if (n < least) throw new Error(`${file} has only ${n} entries`);
}
const text = [...names].sort(([a], [b]) => a < b ? -1 : 1).map(([k, v]) => `${k}\t${v}`).join('\n') + '\n';
const out = join(dirname(fileURLToPath(import.meta.url)), '..', 'src', 'Nexus.Engine.Monitoring', 'oui.txt.gz');
const packed = gzipSync(text, { level: 9 });
writeFileSync(out, packed);
console.log(`${names.size} names, ${packed.length} bytes`);
