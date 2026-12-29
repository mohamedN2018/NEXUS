// Turns public filter lists into what Chrome understands: rules that Chrome itself applies to requests, and names of page
// elements that are hidden. A line that Chrome cannot express is left out, never guessed. No code of a list is ever run.
const TYPES = {
  script: 'script', image: 'image', stylesheet: 'stylesheet', css: 'stylesheet', xmlhttprequest: 'xmlhttprequest', xhr: 'xmlhttprequest', subdocument: 'sub_frame', frame: 'sub_frame',
  object: 'object', ping: 'ping', beacon: 'ping', websocket: 'websocket', font: 'font', media: 'media', other: 'other',
};
const ALL_TYPES = [...new Set(Object.values(TYPES))];
export const MAX_RULES = 29000, MAX_REGEX = 900;
export const PRIORITY = { block: 1, allow: 2, important: 3, site: 10, off: 20 };

const isHost = h => h.length < 254 && /^(?!-)[a-z0-9_-]+(\.[a-z0-9_-]+)+$/.test(h);
const add = (map, key, value) => { const l = map.get(key); if (l) l.push(value); else map.set(key, [value]); };

export class Filters {
  constructor() {
    this.hosts = new Map();    // Conditions as text -> domains. One rule of Chrome holds any number of domains.
    this.patterns = new Map(); // The same for address patterns -> conditions.
    this.popups = new Set();   // Domains that only exist to open windows with ads.
    this.generic = new Map();  // Class or id -> selectors.
    this.everywhere = new Set();
    this.sites = new Map();    // Site -> selectors.
    this.except = new Map();   // Site -> selectors that must stay visible there. '' stands for every site.
    this.noGeneric = new Set();
    this.noHiding = new Set();
    this.skipped = 0;
  }

  /** A plain list with one domain per line. */
  addDomains(text, popup) {
    for (const line of text.split('\n')) {
      const h = line.trim().toLowerCase();
      if (!isHost(h)) continue;
      if (popup) this.popups.add(h); else add(this.hosts, '{}', h);
    }
  }

  addList(text) { for (const line of text.split('\n')) this.addLine(line.trim()); }

  addLine(s) {
    if (s.length < 3 || s[0] === '!' || s[0] === '[' && s.startsWith('[Adblock')) return;
    const c = /^([^#/|@"!]*)#(@?)(\??)#(.+)$/.exec(s);
    if (c) { this.addHiding(c[1], c[2] === '@', c[4]); return; }
    if (/^[^#/|@"!]*#[@?$%]*#|^[^/|]*#[@$%?]+#/.test(s) || s.startsWith('##')) { this.skipped++; return; }
    this.addRequest(s);
  }

  addHiding(domains, except, selector) {
    selector = selector.replaceAll(':-abp-has(', ':has(').trim();
    // Only what every browser understands. The rest needs code that runs in the page.
    if (/^\+js|:-abp-|:has-text|:contains|:upward|:matches-|:xpath|:style\(|:remove|:min-text|:watch-attr|:others|:nth-ancestor|[{}]|\/\*|^\^/.test(selector) || selector.length > 1000) { this.skipped++; return; }
    if (!domains) {
      if (except) { add(this.except, '', selector); return; }
      const key = /^([.#][\w-]+)/.exec(selector);
      // A list such as ".a, .b" starts with one name but means more.
      if (key && !selector.includes(',')) add(this.generic, key[1], selector); else this.everywhere.add(selector);
      return;
    }
    for (const raw of domains.toLowerCase().split(',')) {
      const d = raw.trim();
      if (d[0] === '~') { if (isHost(d.slice(1))) add(this.except, d.slice(1), selector); if (!domains.split(',').some(x => x.trim()[0] !== '~')) this.everywhere.add(selector); continue; }
      if (!isHost(d)) { this.skipped++; continue; }
      add(except ? this.except : this.sites, d, selector);
    }
  }

  addRequest(s) {
    const allow = s.startsWith('@@');
    if (allow) s = s.slice(2);
    let options = '';
    // A pattern may hold a "$" itself; options are what follows the last one, if it looks like options.
    const at = s.lastIndexOf('$');
    if (at >= 0 && /^[~\w-]+(=[^,]*)?(,[~\w-]+(=[^,]*)?)*$/.test(s.slice(at + 1))) { options = s.slice(at + 1); s = s.slice(0, at); }

    const c = {}, types = new Set(), not = new Set();
    let important = false, popup = false, page = false, hiding = '';
    for (const o of options ? options.split(',') : []) {
      const [name, value] = o.split(/=(.*)/s), key = name.replace(/^~/, ''), no = name[0] === '~';
      if (TYPES[key]) (no ? not : types).add(TYPES[key]);
      else if (key === 'third-party' || key === '3p') c.domainType = no ? 'firstParty' : 'thirdParty';
      else if (key === 'first-party' || key === '1p') c.domainType = no ? 'thirdParty' : 'firstParty';
      else if (key === 'match-case') c.isUrlFilterCaseSensitive = true;
      else if (key === 'important') important = true;
      else if (key === 'popup') popup = true;
      else if (key === 'document' || key === 'doc') page = true;
      else if (key === 'all') popup = true;
      else if ((key === 'generichide' || key === 'ghide') && allow) hiding = 'generic';
      else if ((key === 'elemhide' || key === 'ehide') && allow) hiding = 'all';
      else if (key === 'domain' || key === 'from') {
        const names = value.toLowerCase().split('|'), yes = names.filter(d => d[0] !== '~'), out = names.filter(d => d[0] === '~').map(d => d.slice(1)).filter(isHost);
        const good = yes.filter(isHost);
        if (yes.length && !good.length) { this.skipped++; return; } // Such as "google.*", which Chrome does not know.
        if (good.length) c.initiatorDomains = good.sort();
        if (out.length) c.excludedInitiatorDomains = out.sort();
      } else if (key === 'denyallow') { const d = value.toLowerCase().split('|').filter(isHost); if (d.length) c.excludedRequestDomains = d.sort(); }
      else { this.skipped++; return; } // Changes of headers, redirects and the like.
    }

    const host = /^\|\|([a-z0-9._-]+)\^?$/i.exec(s)?.[1].toLowerCase();
    if (hiding) { if (host && isHost(host)) (hiding === 'all' ? this.noHiding : this.noGeneric).add(host); if (types.size + not.size === 0 && !page) return; }
    if (popup && !allow && host && isHost(host) && !c.initiatorDomains && !c.domainType?.startsWith('first')) this.popups.add(host);
    if (popup && options.split(',').every(o => o === 'popup' || /^(~?third-party|3p|domain=|from=)/.test(o))) return; // Only about new windows.
    if (page && allow) { if (host && isHost(host) && !types.size) { add(this.hosts, JSON.stringify({ allow, page }), host); return; } }
    else if (page && !types.size) { this.skipped++; return; }

    if (types.size) c.resourceTypes = [...types].sort();
    else if (not.size) c.resourceTypes = ALL_TYPES.filter(t => !not.has(t)).sort();
    const key = JSON.stringify({ allow: allow || undefined, important: important || undefined, ...c });
    if (host && isHost(host)) { delete c.isUrlFilterCaseSensitive; add(this.hosts, JSON.stringify({ allow: allow || undefined, important: important || undefined, ...c }), host); return; }
    if (!/^[\x21-\x7e]+$/.test(s) || s.startsWith('||*') || s === '*' && !c.initiatorDomains) { this.skipped++; return; }
    if (s === '' || s === '*') { if (!c.initiatorDomains) { this.skipped++; return; } s = '*'; }
    add(this.patterns, s, key);
  }

  /** Rules for Chrome, the most useful first. Chrome accepts a limited number; how many did not fit is told. */
  rules(firstId = 100) {
    const rules = [];
    let id = firstId, left = 0, regex = 0;
    const action = (o, page) => ({ type: page ? 'allowAllRequests' : o.allow ? 'allow' : 'block' });
    const priority = o => o.important && !o.allow ? PRIORITY.important : o.allow ? PRIORITY.allow : PRIORITY.block;
    for (const [key, hosts] of this.hosts) {
      const { allow, important, page, ...c } = JSON.parse(key);
      rules.push({ id: id++, priority: priority({ allow, important }), action: action({ allow }, page), condition: { ...c, ...(page ? { resourceTypes: ['main_frame', 'sub_frame'] } : {}), requestDomains: [...new Set(hosts)] } });
    }
    if (this.popups.size) rules.push({ id: id++, priority: PRIORITY.block, action: { type: 'block' }, condition: { requestDomains: [...this.popups], resourceTypes: ['main_frame'] } });
    // Exceptions first: without them a list breaks sites.
    const all = [...this.patterns].flatMap(([s, keys]) => [...new Set(keys)].map(k => [s, JSON.parse(k)]));
    for (const [s, { allow, important, ...c }] of [...all.filter(x => x[1].allow), ...all.filter(x => !x[1].allow)]) {
      const isRegex = s.length > 2 && s[0] === '/' && s.endsWith('/');
      if (rules.length >= MAX_RULES || isRegex && regex >= MAX_REGEX) { left++; continue; }
      if (isRegex) regex++;
      rules.push({ id: id++, priority: priority({ allow, important }), action: action({ allow }), condition: { ...c, ...(isRegex ? { regexFilter: s.slice(1, -1) } : { urlFilter: s }) } });
    }
    return { rules, left };
  }

  /** What the pages need, as plain data for the store. */
  hiding() {
    const never = new Set(this.except.get('') ?? []);
    const object = m => Object.fromEntries([...m].filter(([k]) => k !== '').map(([k, v]) => [k, [...new Set(v)].filter(x => !never.has(x))]).filter(([, v]) => v.length));
    return { generic: object(this.generic), everywhere: [...this.everywhere].filter(x => !never.has(x)), sites: object(this.sites), except: Object.fromEntries([...this.except].filter(([k]) => k !== '')), noGeneric: [...this.noGeneric], noHiding: [...this.noHiding] };
  }
}

/** "a.b.example.com" -> itself and every domain above it. */
export function parents(host) {
  const all = [];
  for (let h = host; h.includes('.'); h = h.slice(h.indexOf('.') + 1)) all.push(h);
  return all;
}

/** What is hidden on one site from the start, and which selectors must stay visible. */
export function forSite(hiding, host) {
  const up = parents(host), pick = map => up.flatMap(h => Object.hasOwn(map, h) ? map[h] : []);
  if (up.some(h => hiding.noHiding.includes(h))) return { selectors: [], keep: new Set(), generic: false };
  const keep = new Set(pick(hiding.except)), generic = !up.some(h => hiding.noGeneric.includes(h));
  return { selectors: [...pick(hiding.sites), ...(generic ? hiding.everywhere : [])].filter(s => !keep.has(s)), keep, generic };
}

/** One rule for each selector: a browser throws away a whole rule when one part of it is wrong. */
export const css = selectors => selectors.map(s => s + '{display:none!important}').join('\n');
