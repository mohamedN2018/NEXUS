// Runs the extension in a real Chrome with a profile of its own that is thrown away, against pages on this PC, and checks
// that ads are blocked and normal content is not. The filter lists come from their authors, so it needs the internet.
// Usage: node build/extension-test.mjs [--shot folder] [--off] [address …]   With addresses, these are opened instead and their
// numbers shown; --off does it without blocking, to compare.
import { spawn } from 'node:child_process';
import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const args = process.argv.slice(2), shotAt = args.indexOf('--shot'), shots = shotAt >= 0 ? args.splice(shotAt, 2)[1] : null, offAt = args.indexOf('--off'), off = offAt >= 0 && !!args.splice(offAt, 1);
const chrome = [process.env.NEXUS_CHROME, 'C:/Program Files/Google/Chrome/Application/chrome.exe', 'C:/Program Files (x86)/Google/Chrome/Application/chrome.exe'].find(f => f && fs.existsSync(f));
if (!chrome) { console.log('SKIP Chrome is missing'); process.exit(2); }
const root = path.resolve(import.meta.dirname, '..'), profile = fs.mkdtempSync(path.join(os.tmpdir(), 'nexus-chrome-'));
const hits = [];
const PAGE = `<!doctype html><meta charset=utf-8><title>t</title>
<p id=text>Normal text</p><div class="content-main" id=good>Good</div>
<div class="sponsored-ad" id=x1>ad</div>
<script src="/app.js"></script><script src="http://ads.doubleclick.net/tag.js"></script><script src="http://good.test/lib.js"></script>
<img id=pic src="http://good.test/photo.png"><iframe id=frame src="http://ads.doubleclick.net/frame.html"></iframe>
<a id=pop href=# onclick="window.open('http://' + document.body.dataset.pop + '/x')">open</a>
<script>setTimeout(() => { const d = document.createElement('div'); d.className = 'x sponsored-ad'; d.id = 'late'; d.textContent = 'late ad'; document.body.append(d); }, 300)</script>`;
const server = http.createServer((q, r) => {
  hits.push(q.headers.host + q.url);
  r.setHeader('content-type', q.url.endsWith('.js') ? 'text/javascript' : q.url.endsWith('.png') ? 'image/png' : 'text/html');
  r.end(q.url.endsWith('.js') ? `window.loaded = (window.loaded ?? []).concat('${q.headers.host}')` : q.url.startsWith('/watch') ? '<title>yt</title><script>var ytInitialPlayerResponse = JSON.parse(\'{"adPlacements":[1],"videoDetails":{"title":"v"}}\');</script>' : q.url === '/' || q.url === '/shop' ? PAGE : 'x');
}).listen(0, '127.0.0.1');
await new Promise(r => server.once('listening', r));
const at = `127.0.0.1:${server.address().port}`;
const map = ['good.test', 'news.test', 'ads.doubleclick.net', 'popads.net', 'popcash.net'].map(h => `MAP ${h} ${at}`).join(',');
// NEXUS_BROWSER_PIPE: the requests of this test do not appear in the NEXUS window of the user.
const real = args.length > 0;
const p = spawn(chrome, [`--user-data-dir=${profile}`, '--remote-debugging-pipe', '--enable-unsafe-extension-debugging', '--headless=new', '--no-first-run', '--no-default-browser-check', '--disable-features=HttpsUpgrades,HttpsFirstBalancedModeAutoEnable', '--window-size=1280,900', ...(real ? [] : [`--host-resolver-rules=${map}`]), 'about:blank'],
  { stdio: ['ignore', 'ignore', 'ignore', 'pipe', 'pipe'], env: { ...process.env, NEXUS_BROWSER_PIPE: 'nexus-extension-test-' + process.pid } });
let next = 1, buffer = '';
const calls = new Map();
p.stdio[4].setEncoding('utf8').on('data', d => { buffer += d; const parts = buffer.split('\0'); buffer = parts.pop(); for (const x of parts) { const m = JSON.parse(x); if (m.id && calls.has(m.id)) { const [ok, bad] = calls.get(m.id); calls.delete(m.id); m.error ? bad(new Error(m.error.message)) : ok(m.result); } } });
const cdp = (method, params = {}, sessionId) => new Promise((ok, bad) => { const id = next++; calls.set(id, [ok, bad]); p.stdio[3].write(JSON.stringify({ id, method, params, sessionId }) + '\0'); setTimeout(() => calls.delete(id) && bad(new Error(method + ' did not answer')), 40000); });
const wait = ms => new Promise(r => setTimeout(r, ms));
let failed = 0;
const check = (name, ok, detail = '') => { if (!ok) failed++; console.log(ok ? 'PASS' : 'FAIL', name, detail); };
const attach = async targetId => (await cdp('Target.attachToTarget', { targetId, flatten: true })).sessionId;
const run = async (s, expression) => { const r = await cdp('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true }, s); if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description ?? r.exceptionDetails.text); return r.result.value; };
const open = async (url, ms = 1500) => { const { targetId } = await cdp('Target.createTarget', { url }); const s = await attach(targetId); await wait(ms); return { s, targetId, close: () => cdp('Target.closeTarget', { targetId }) }; };
const SHOWN = id => `(e => !!e && getComputedStyle(e).display !== 'none')(document.getElementById('${id}'))`;
const shot = async (s, name) => { if (shots) { fs.mkdirSync(shots, { recursive: true }); fs.writeFileSync(path.join(shots, name + '.png'), Buffer.from((await cdp('Page.captureScreenshot', {}, s)).data, 'base64')); } };

try {
  const { id } = await cdp('Extensions.loadUnpacked', { path: path.join(root, 'browser-extension') });
  const popup = await open(`chrome-extension://${id}/popup.html`, 500);
  const ask = m => run(popup.s, `chrome.runtime.sendMessage(${JSON.stringify(m)})`);
  let state;
  for (let i = 0; i < 80; i++) { state = await ask({ t: 'status' }); if (state && !state.busy && (state.rules || state.error)) break; await wait(500); }
  check('the lists are in force', state.rules > 10000 && !state.error, `${state.rules} rules, ${state.domains} domains, ${state.left} left out ${state.error}`);

  if (off) await ask({ t: 'switch', on: false });
  if (real) for (const url of args) {
    const before = (await ask({ t: 'status' })).blocked, t = await open(url, 15000);
    await shot(t.s, new URL(url).hostname + (off ? '-off' : '-on'));
    console.log(url, 'blocked', (await ask({ t: 'status' })).blocked - before, await run(t.s, `JSON.stringify({ title: document.title.slice(0, 60), text: document.body.innerText.length, plan: typeof ytInitialPlayerResponse === 'object' ? [!!ytInitialPlayerResponse?.adPlacements, !!ytInitialPlayerResponse?.videoDetails, document.querySelector('video')?.currentTime] : undefined })`));
    await t.close();
  }
  else {
    let t = await open('http://news.test/');
    const loaded = () => run(t.s, 'JSON.stringify(window.loaded ?? [])');
    check('ad script is blocked, others run', await loaded() === '["news.test","good.test"]', await loaded());
    check('nothing reached the ad server', !hits.some(h => h.startsWith('ads.doubleclick')));
    check('normal content stays', await run(t.s, SHOWN('text')) && await run(t.s, SHOWN('good')) && await run(t.s, SHOWN('pic')));
    check('known ad places are hidden', !await run(t.s, SHOWN('x1')));
    check('ad places that come later are hidden', !await run(t.s, SHOWN('late')));
    check('the empty frame of an ad is hidden', !await run(t.s, SHOWN('frame')));
    await shot(t.s, 'page');
    const tabs = async () => (await cdp('Target.getTargets')).targetInfos.filter(x => x.type === 'page').length, n = await tabs();
    await run(t.s, `document.body.dataset.pop = 'popads.net'`);
    await cdp('Runtime.evaluate', { expression: `document.getElementById('pop').click()`, userGesture: true }, t.s);
    await wait(1500);
    check('a window with an ad is closed', await tabs() === n && !hits.some(h => h.startsWith('popads')), `${await tabs()} of ${n}`);
    await run(t.s, `document.body.dataset.pop = 'good.test'`);
    await cdp('Runtime.evaluate', { expression: `document.getElementById('pop').click()`, userGesture: true }, t.s);
    await wait(1000);
    check('a normal window opens', await tabs() === n + 1);
    await t.close();

    await ask({ t: 'site', host: 'news.test', block: false });
    t = await open('http://news.test/shop');
    check('a site without blocking shows everything', (await loaded()).includes('doubleclick') && await run(t.s, SHOWN('x1')), await loaded());
    await t.close();
    await ask({ t: 'site', host: 'news.test', block: true });
    t = await open('http://news.test/');
    check('and is blocked again afterwards', !(await loaded()).includes('doubleclick') && !await run(t.s, SHOWN('x1')));
    await t.close();
    await ask({ t: 'switch', on: false });
    t = await open('http://news.test/');
    check('the switch turns everything off', (await loaded()).includes('doubleclick') && await run(t.s, SHOWN('x1')));
    await t.close();
    await ask({ t: 'switch', on: true });
    check('the script for YouTube is there', await run(popup.s, `chrome.scripting.getRegisteredContentScripts().then(x => x.length === 1 && x[0].world === 'MAIN')`));
    // Chrome opens YouTube with HTTPS only, so its script is tried on a page of this test.
    t = await open('about:blank', 200);
    await cdp('Page.enable', {}, t.s);
    await cdp('Page.addScriptToEvaluateOnNewDocument', { source: fs.readFileSync(path.join(root, 'browser-extension/youtube.js'), 'utf8') }, t.s);
    await cdp('Page.navigate', { url: 'http://good.test/watch' }, t.s);
    await wait(700);
    check('YouTube gets no plan of ads and keeps the video', await run(t.s, `!('adPlacements' in ytInitialPlayerResponse) && ytInitialPlayerResponse.videoDetails.title === 'v'`));
    await t.close();
    state = await ask({ t: 'status' });
    check('blocked requests are counted', state.blocked >= 5, state.blocked);
    await run(popup.s, 'location.reload()'); await wait(800); await shot(popup.s, 'popup');
  }
} catch (e) { check('no error in the test', false, e.stack); }
finally {
  await cdp('Browser.close').catch(() => p.kill());
  server.close(); server.closeAllConnections();
  await wait(1500);
  try { fs.rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 300 }); } catch (e) { console.log('left behind:', profile, e.code); }
}
console.log(failed === 0 ? 'ALL PASSED' : failed + ' failed');
process.exit(failed ? 1 : 0);
