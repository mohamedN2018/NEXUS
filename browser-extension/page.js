// Runs beside every page. It tells the worker which class names and ids the page uses, and nothing else: no text, no
// addresses, no form contents. The worker answers by hiding the ones that filter lists know as ads.
(() => {
  const seen = new Set();
  let waiting = [], timer = 0;
  const send = m => { try { return chrome.runtime.sendMessage(m).catch(() => undefined); } catch { return Promise.resolve(undefined); } }; // The extension was replaced.

  function look(e) {
    if (e.id && typeof e.id === 'string') note('#' + e.id);
    for (const c of e.classList ?? []) note('.' + c);
  }
  function note(key) { if (key.length < 120 && !seen.has(key)) { seen.add(key); waiting.push(key); } }
  function flush() { timer = 0; const keys = waiting; waiting = []; for (let i = 0; i < keys.length; i += 5000) send({ t: 'seen', keys: keys.slice(i, i + 5000) }); }
  function later() { if (waiting.length) timer ||= setTimeout(flush, 40); }
  function scan(root) { look(root); for (const e of root.querySelectorAll('[class],[id]')) look(e); }

  send({ t: 'start' }).then(r => {
    if (!r?.on || !r.generic) return;
    const start = () => {
      scan(document.documentElement);
      flush();
      new MutationObserver(list => {
        for (const m of list) if (m.type === 'attributes') look(m.target); else for (const n of m.addedNodes) if (n.nodeType === 1) scan(n);
        later();
      }).observe(document.documentElement, { subtree: true, childList: true, attributes: true, attributeFilter: ['class', 'id'] });
    };
    if (document.documentElement) start(); else document.addEventListener('DOMContentLoaded', start, { once: true });
  });

  chrome.runtime.onMessage.addListener(m => {
    if (m?.t !== 'gone') return;
    for (const e of document.querySelectorAll('iframe,img')) if (e.src === m.url || e.currentSrc === m.url) e.style.setProperty('display', 'none', 'important');
  });
})();
