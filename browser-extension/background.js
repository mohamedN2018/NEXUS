// The two parts of the extension: the list of requests for the NEXUS window (requests.js) and the ad blocker.
// The ad blocker downloads public filter lists from their authors once a day. Chrome itself applies them to the requests;
// this worker never sees the content of a page. Nothing about the pages you visit leaves this PC.
import { connect, report } from './requests.js';
import { Filters, PRIORITY, parents, forSite, css } from './filters.js';

const RAW = 'https://raw.githubusercontent.com/hagezi/dns-blocklists/main/wildcard/';
export const LISTS = [
  { name: 'EasyList', url: 'https://easylist.to/easylist/easylist.txt', min: 20000 },
  { name: 'Liste AR', url: 'https://easylist-downloads.adblockplus.org/Liste_AR.txt', min: 300 },
  { name: 'EasyPrivacy', url: 'https://easylist.to/easylist/easyprivacy.txt', min: 10000 },
  { name: 'HaGeZi Pro', url: RAW + 'pro-onlydomains.txt', min: 50000, domains: true },
  { name: 'HaGeZi Popups', url: RAW + 'popupads-onlydomains.txt', min: 5000, domains: true, popup: true },
];
const DAY = 24 * 3600 * 1000, ID_OFF = 1, ID_ALLOWED = 2, FIRST = 100;
const BLOCKED = 'net::ERR_BLOCKED_BY_CLIENT';
const standard = { on: true, allowed: [], updated: 0, rules: 0, domains: 0, left: 0, error: '', blocked: 0 };

let ads = null, hiding = null;
const load = (async () => {
  const s = await chrome.storage.local.get(['ads', 'hiding']);
  ads = { ...standard, ...s.ads };
  hiding = s.hiding ?? null;
  tell();
})();
const save = () => { tell(); return chrome.storage.local.set({ ads }); };
const tell = () => report({ on: ads.on, rules: ads.rules, domains: ads.domains, blocked: ads.blocked, updated: ads.updated, allowed: ads.allowed.length, busy: updating !== null, error: ads.error, version: chrome.runtime.getManifest().version });

// ---- Lists -------------------------------------------------------------------------------------------------------------

async function fetchList(l) {
  const r = await fetch(l.url, { cache: 'no-cache', credentials: 'omit', signal: AbortSignal.timeout(60000) });
  if (!r.ok) throw new Error(`${l.name}: ${r.status}`);
  const text = await r.text();
  // An error page or a part of a list must not replace a good one.
  if (text.split('\n').length < l.min) throw new Error(`${l.name}: incomplete`);
  return text;
}

let updating = null;
export function update(force) {
  return updating ??= (async () => {
    try {
      await load;
      if (!force && Date.now() - ads.updated < DAY && ads.rules > 0 && hiding) return;
      tell();
      const texts = await Promise.all(LISTS.map(fetchList));
      const f = new Filters();
      LISTS.forEach((l, i) => l.domains ? f.addDomains(texts[i], l.popup) : f.addList(texts[i]));
      let { rules, left } = f.rules(FIRST);
      const good = await Promise.all(rules.map(async r => !r.condition.regexFilter || (await chrome.declarativeNetRequest.isRegexSupported({ regex: r.condition.regexFilter })).isSupported));
      rules = rules.filter((_, i) => good[i]);
      const old = (await chrome.declarativeNetRequest.getDynamicRules()).map(r => r.id).filter(id => id >= FIRST);
      // One step: Chrome keeps the old rules when the new ones are refused.
      await chrome.declarativeNetRequest.updateDynamicRules({ removeRuleIds: old, addRules: rules });
      hiding = f.hiding();
      Object.assign(ads, { updated: Date.now(), rules: rules.length, domains: rules.reduce((n, r) => n + (r.condition.requestDomains?.length ?? 0), 0), left, error: '' });
      await chrome.storage.local.set({ hiding });
    } catch (e) { ads.error = String(e?.message ?? e).slice(0, 200); }
    finally { updating = null; await save(); }
  })();
}

/** The switch and the sites without blocking are rules above all others, so they work at once. */
async function applyChoice() {
  const frames = ['main_frame', 'sub_frame'], add = [];
  if (!ads.on) add.push({ id: ID_OFF, priority: PRIORITY.off, action: { type: 'allowAllRequests' }, condition: { resourceTypes: frames } });
  if (ads.allowed.length) add.push({ id: ID_ALLOWED, priority: PRIORITY.site, action: { type: 'allowAllRequests' }, condition: { requestDomains: ads.allowed, resourceTypes: ['main_frame'] } });
  await chrome.declarativeNetRequest.updateDynamicRules({ removeRuleIds: [ID_OFF, ID_ALLOWED], addRules: add });
  // YouTube needs a script inside its page. It is only there while ads are blocked on YouTube.
  const id = 'youtube', want = active('www.youtube.com', true), has = (await chrome.scripting.getRegisteredContentScripts({ ids: [id] })).length > 0;
  if (want && !has) await chrome.scripting.registerContentScripts([{ id, js: ['youtube.js'], matches: ['*://*.youtube.com/*', '*://*.youtube-nocookie.com/*'], runAt: 'document_start', allFrames: true, world: 'MAIN' }]);
  if (!want && has) await chrome.scripting.unregisterContentScripts({ ids: [id] });
  await save();
}

const active = (host, withoutLists) => ads.on && (withoutLists || !!hiding) && !parents(host).some(h => ads.allowed.includes(h));

// ---- Page elements -----------------------------------------------------------------------------------------------------

/** The site in the tab decides, also for frames in it. */
function topHost(sender) { try { return new URL(sender.tab?.url ?? sender.url).hostname; } catch { return ''; } }
const hostOf = url => { try { return new URL(url).hostname; } catch { return ''; } };

function hide(sender, selectors) {
  if (selectors.length === 0 || !sender.tab) return;
  chrome.scripting.insertCSS({ target: { tabId: sender.tab.id, ...(sender.documentId ? { documentIds: [sender.documentId] } : { frameIds: [sender.frameId ?? 0] }) }, css: css(selectors), origin: 'USER' }).catch(() => { }); // The page may be gone.
}

async function onMessage(m, sender) {
  await load;
  if (sender.id !== chrome.runtime.id) return;
  const fromPage = !!sender.tab && !sender.url?.startsWith(chrome.runtime.getURL(''));
  if (fromPage) {
    const top = topHost(sender);
    if (!active(top)) return { on: false };
    const site = forSite(hiding, hostOf(sender.url) || top);
    if (m.t === 'start') { hide(sender, site.selectors); return { on: true, generic: site.generic }; }
    if (m.t === 'seen' && site.generic && Array.isArray(m.keys)) hide(sender, m.keys.slice(0, 5000).flatMap(k => typeof k === 'string' && Object.hasOwn(hiding.generic, k) ? hiding.generic[k] : []).filter(s => !site.keep.has(s)));
    return;
  }
  // From here on only the small window of the extension may ask.
  if (m.t === 'status') return { ...ads, busy: updating !== null, lists: LISTS.map(l => l.name) };
  if (m.t === 'switch') { ads.on = m.on === true; await applyChoice(); return ads; }
  if (m.t === 'site' && /^[a-z0-9.-]+$/.test(m.host)) { ads.allowed = m.block ? ads.allowed.filter(h => !parents(m.host).includes(h)) : [...new Set([...ads.allowed, m.host])]; await applyChoice(); return ads; }
  if (m.t === 'update') { await update(true); return ads; }
}
chrome.runtime.onMessage.addListener((m, sender, answer) => { onMessage(m, sender).then(answer, () => answer()); return true; });

// ---- What was blocked --------------------------------------------------------------------------------------------------

const opened = new Map(); // Tabs that a page opened -> time.
chrome.webNavigation.onCreatedNavigationTarget.addListener(d => { opened.set(d.tabId, Date.now()); if (opened.size > 200) opened.delete(opened.keys().next().value); });
chrome.tabs.onRemoved.addListener(id => { opened.delete(id); counts.delete(id); });

const counts = new Map();
let saving = 0;
chrome.webRequest.onErrorOccurred.addListener(async d => {
  if (d.error !== BLOCKED) return;
  await load;
  if (!ads.on) return; // Another extension did it.
  ads.blocked++;
  saving ||= setTimeout(() => { saving = 0; save(); }, 3000);
  if (d.tabId < 0) return;
  // A window that a page opened for an ad is closed. One that you opened yourself stays and says what happened.
  if (d.type === 'main_frame') { if (Date.now() - (opened.get(d.tabId) ?? 0) < 15000) chrome.tabs.remove(d.tabId).catch(() => { }); return; }
  const n = (counts.get(d.tabId) ?? 0) + 1;
  counts.set(d.tabId, n);
  chrome.action.setBadgeText({ tabId: d.tabId, text: n > 999 ? '999+' : String(n) }).catch(() => { });
  // The empty place of a blocked frame or picture goes away too.
  if (d.type === 'sub_frame' || d.type === 'image') chrome.tabs.sendMessage(d.tabId, { t: 'gone', url: d.url }, { frameId: d.type === 'sub_frame' ? Math.max(0, d.parentFrameId) : d.frameId }).catch(() => { });
}, { urls: ['<all_urls>'] });
chrome.webNavigation.onCommitted.addListener(d => { if (d.frameId === 0) counts.delete(d.tabId); });

// ---- Start -------------------------------------------------------------------------------------------------------------

/** An update of NEXUS replaces the files of this extension. Chrome keeps running the old ones until somebody says so. */
async function followFiles() {
  try { if ((await (await fetch(chrome.runtime.getURL('manifest.json'), { cache: 'no-store' })).json()).version !== chrome.runtime.getManifest().version) chrome.runtime.reload(); } catch { } // Files are being replaced now.
}

chrome.action.setBadgeBackgroundColor({ color: '#5b5f66' }).catch(() => { });
chrome.alarms.get('hour').then(a => a ?? chrome.alarms.create('hour', { periodInMinutes: 60, delayInMinutes: 1 }));
chrome.alarms.onAlarm.addListener(async () => { await followFiles(); update(false); });
chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(async () => { connect(); await load; await applyChoice(); });
update(false);
