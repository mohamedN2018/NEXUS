// Watches requests; never changes or delays them. Per request it keeps: page host, address without the part after "?",
// method, kind, server address, result and duration. It never asks for headers, cookies, bodies or page content, and it
// cannot run in incognito windows. The only receiver is the NEXUS program on this PC.
const HOST = 'com.nexus.browser';
const RETRY_MS = 15000, FLUSH_MS = 400, MAX_WAITING = 2000;

let port = null, retryAt = 0, waiting = [], timer = 0, state = null;
const pages = new Map();   // Tab -> host of the page in it.
const started = new Map(); // Request -> start time.

export function connect() {
  if (port || Date.now() < retryAt) return;
  retryAt = Date.now() + RETRY_MS;
  port = chrome.runtime.connectNative(HOST); // An open port also keeps this worker alive.
  port.onDisconnect.addListener(() => { void chrome.runtime.lastError; port = null; });
  if (state) try { port.postMessage({ items: [], ads: state }); } catch { port = null; }
}

/** Tells the NEXUS window how the ad blocker is doing: on or off, and how many. No addresses. */
export function report(ads) { state = ads; timer ||= setTimeout(flush, FLUSH_MS); }

function flush() {
  timer = 0;
  connect();
  const items = waiting;
  waiting = [];
  if (!port) return; // NEXUS is not installed or the feature is off: forget them.
  try {
    if (items.length === 0 && state) port.postMessage({ items: [], ads: state });
    for (let i = 0; i < items.length; i += 200) port.postMessage({ items: items.slice(i, i + 200), ads: state ?? undefined });
  } catch { port = null; }
}

function hostOf(url) { try { return new URL(url).hostname; } catch { return ''; } }

function add(d, extra) {
  let u;
  try { u = new URL(d.url); } catch { return; }
  const from = started.get(d.requestId);
  if (!extra.more) started.delete(d.requestId);
  delete extra.more;
  if (waiting.length >= MAX_WAITING) return;
  waiting.push({
    t: Math.round(from ?? d.timeStamp),
    p: (d.type === 'main_frame' ? u.hostname : pages.get(d.tabId)) || hostOf(d.initiator) || u.hostname,
    u: `${u.protocol}//${u.host}${u.pathname.slice(0, 2000)}`, // No user name, password, query or fragment.
    q: u.search.length > 1,
    m: d.method, k: d.type, i: d.ip, c: d.fromCache === true, ...extra,
    d: from === undefined ? undefined : Math.max(0, Math.round((d.timeStamp - from) * 10) / 10),
  });
  timer ||= setTimeout(flush, FLUSH_MS);
}

const all = { urls: ['<all_urls>'] };
chrome.webRequest.onBeforeRequest.addListener(d => {
  // A page that is only being prepared in the background does not replace the one in the tab yet.
  if (d.type === 'main_frame' && d.tabId >= 0 && d.documentLifecycle !== 'prerender') { pages.delete(d.tabId); pages.set(d.tabId, hostOf(d.url)); if (pages.size > 500) pages.delete(pages.keys().next().value); }
  if (!started.has(d.requestId)) started.set(d.requestId, d.timeStamp);
  if (started.size > 5000) started.delete(started.keys().next().value);
}, all);
chrome.webRequest.onBeforeRedirect.addListener(d => add(d, { s: d.statusCode, more: true }), all);
chrome.webRequest.onCompleted.addListener(d => add(d, { s: d.statusCode }), all);
chrome.webRequest.onErrorOccurred.addListener(d => add(d, { e: d.error }), all);
