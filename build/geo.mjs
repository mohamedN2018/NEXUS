// Packs the monthly DB-IP country list and the IPtoASN list into src/Nexus.Engine.Browser/geo.nxg.
// Usage: node build/geo.mjs dbip-country-lite-YYYY-MM.csv.gz ip2asn-combined.tsv.gz YYYY-MM
import { readFileSync, writeFileSync } from 'node:fs';
import { gunzipSync, brotliCompressSync, constants } from 'node:zlib';

const [, , countryFile, asnFile, month] = process.argv;
if (!/^\d{4}-\d{2}$/.test(month ?? '')) throw new Error('Give both files and the month of the data.');
const lines = f => gunzipSync(readFileSync(f)).toString('utf8').split('\n').filter(Boolean);
const v4 = a => a.split('.').reduce((n, p) => n * 256n + BigInt(p), 0n);
/** Upper half of an IPv6 address. Networks are never split below /64, so the rest carries no information. */
function v6(a) {
  if (a.includes('.')) { const i = a.lastIndexOf(':'), n = v4(a.slice(i + 1)); a = `${a.slice(0, i)}:${(n >> 16n).toString(16)}:${(n & 0xffffn).toString(16)}`; }
  const [h, t] = a.split('::'), head = h ? h.split(':') : [], tail = t ? t.split(':') : [];
  const all = t === undefined ? head : [...head, ...Array(8 - head.length - tail.length).fill('0'), ...tail];
  return all.slice(0, 4).reduce((n, p) => (n << 16n) | BigInt(parseInt(p, 16)), 0n);
}

/** Sorted starts with a value each; the value holds until the next start. 0 means unknown. */
function table(rows) {
  rows.sort((a, b) => (a[0] < b[0] ? -1 : a[0] > b[0] ? 1 : 0));
  const out = [];
  let next = 0n;
  const put = (start, value) => {
    if (out.length && out.at(-1)[0] === start) out.pop();
    if ((out.at(-1)?.[1] ?? 0) !== value) out.push([start, value]);
  };
  for (const [from, to, value] of rows) {
    if (from > next) put(next, 0);
    if (from >= next) put(from, value);
    if (to + 1n > next) next = to + 1n;
  }
  put(next, 0);
  return out;
}
function varint(bytes, n) { n = BigInt(n); while (n > 127n) { bytes.push(Number(n & 127n) | 128); n >>= 7n; } bytes.push(Number(n)); }
/** Networks whose registered name does not tell people who it is. */
const NAMES = { 8452: 'Telecom Egypt' };
const index = () => { const m = new Map(); return { of(k) { if (!k) return 0; if (!m.has(k)) m.set(k, m.size + 1); return m.get(k); }, keys: () => [...m.keys()] }; };

const countries = index(), owners = index(), c4 = [], c6 = [], o4 = [], o6 = [];
for (const l of lines(countryFile)) {
  const [a, b, code] = l.split(','), six = a.includes(':'), p = six ? v6 : v4;
  (six ? c6 : c4).push([p(a), p(b), countries.of(/^[A-Z]{2}$/.test(code) && code !== 'ZZ' ? code : '')]);
}
for (const l of lines(asnFile)) {
  const [a, b, asn, , text] = l.split('\t'), six = a.includes(':'), p = six ? v6 : v4;
  const dash = text.indexOf(' - '), tail = dash >= 0 ? text.slice(dash + 3).trim() : text;
  // A tail such as "IDDQD-AS" is only another tag, so the registered name in front of it says more.
  const name = asn === '0' ? '' : (NAMES[asn] ?? (dash >= 0 && /^[A-Z0-9_-]+$/.test(tail) ? text.slice(0, dash) : tail)).trim().slice(0, 60);
  (six ? o6 : o4).push([p(a), p(b), owners.of(name)]);
}
const bytes = [...Buffer.from(`NXG1${month}`)];
for (const names of [countries.keys(), owners.keys()]) { const b = Buffer.from(names.join('\n')); varint(bytes, b.length); for (const x of b) bytes.push(x); }
for (const rows of [c4, c6, o4, o6]) {
  const t = table(rows);
  varint(bytes, t.length);
  let last = 0n;
  for (const [s] of t) { varint(bytes, s - last); last = s; }
  for (const [, v] of t) varint(bytes, v);
  console.log(`${rows.length} ranges -> ${t.length}`);
}
const raw = Buffer.from(bytes), packed = brotliCompressSync(raw, { params: { [constants.BROTLI_PARAM_QUALITY]: 11, [constants.BROTLI_PARAM_LGWIN]: 24, [constants.BROTLI_PARAM_SIZE_HINT]: raw.length } });
writeFileSync(new URL('../src/Nexus.Engine.Browser/geo.nxg', import.meta.url), packed);
const names = l => new Intl.DisplayNames([l], { type: 'region' }), en = names('en'), ar = names('ar');
writeFileSync(new URL('../src/Nexus.Engine.Browser/countries.txt', import.meta.url), countries.keys().sort().map(c => `${c}|${en.of(c)}|${ar.of(c)}\n`).join(''));
console.log(`${raw.length} -> ${packed.length} bytes, ${countries.keys().length} countries, ${owners.keys().length} network owners`);
