const arabic = chrome.i18n.getUILanguage().startsWith('ar') || navigator.languages.some(l => l.startsWith('ar'));
const T = arabic ? {
  on: 'منع الإعلانات والمتتبعات', here: 'المنع في هذا الموقع', blocked: 'طلب تم منعه حتى الآن', update: 'تحديث القوائم الآن', busy: 'جارٍ تنزيل القوائم…',
  lists: (r, d, t) => `القوائم: ${r} قاعدة و${d} نطاق، آخر تحديث ${t}`, none: 'لم يتم تنزيل القوائم بعد.', error: 'تعذّر تحديث القوائم. ستعاد المحاولة تلقائيًا.',
  limit: 'إذا لم يعمل موقع، أوقف المنع له هنا ثم أعد تحميله. بعض الإعلانات المدمجة داخل محتوى الموقع قد تظهر.',
} : {
  on: 'Block ads and trackers', here: 'Block on this site', blocked: 'requests blocked so far', update: 'Update the lists now', busy: 'Downloading the lists…',
  lists: (r, d, t) => `Lists: ${r} rules and ${d} domains, updated ${t}`, none: 'The lists have not been downloaded yet.', error: 'The lists could not be updated. This is tried again automatically.',
  limit: 'If a site does not work, turn blocking off for it here and reload it. Some ads that are part of a site’s own content can still appear.',
};
const $ = id => document.getElementById(id), n = x => x.toLocaleString('en');
document.documentElement.dir = arabic ? 'rtl' : 'ltr';
document.documentElement.lang = arabic ? 'ar' : 'en';
for (const e of document.querySelectorAll('[data-t]')) e.textContent = T[e.dataset.t];

const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
let host = '';
try { const u = new URL(tab.url); if (/^https?:$/.test(u.protocol)) host = u.hostname.replace(/^www\./, ''); } catch { } // A page of Chrome itself.
$('site').hidden = !host;
$('host').textContent = host;

function show(s) {
  if (!s) return;
  $('on').checked = s.on;
  $('here').checked = s.on && !s.allowed.some(h => host === h || host.endsWith('.' + h));
  $('here').disabled = !s.on;
  $('count').textContent = n(s.blocked);
  $('lists').textContent = s.busy ? T.busy : s.updated ? T.lists(n(s.rules), n(s.domains), new Date(s.updated).toLocaleString(arabic ? 'ar-EG' : 'en', { dateStyle: 'medium', timeStyle: 'short' })) : T.none;
  $('error').textContent = s.error ? T.error : '';
  $('update').textContent = T.update;
  $('update').disabled = !!s.busy;
}
const ask = m => chrome.runtime.sendMessage(m);
const status = async () => show(await ask({ t: 'status' }));
$('on').onchange = async e => { show(await ask({ t: 'switch', on: e.target.checked })); };
$('here').onchange = async e => { show(await ask({ t: 'site', host, block: e.target.checked })); if (tab.id) chrome.tabs.reload(tab.id); };
$('update').onclick = async () => { $('update').disabled = true; $('lists').textContent = T.busy; await ask({ t: 'update' }); await status(); };
await status();
setInterval(status, 2000);
