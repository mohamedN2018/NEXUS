// YouTube sends its ads from the same servers as its videos, so no list of addresses can tell them apart. This removes the
// plan of the ads from the answers that the player reads. When YouTube changes the format an ad can still start; then it is
// muted and ended at once. YouTube changes this often, so there is no guarantee.
(() => {
  const PLAN = ['adPlacements', 'adSlots', 'playerAds', 'adBreakHeartbeatParams'];
  const clean = o => {
    if (o === null || typeof o !== 'object') return o;
    for (const x of Array.isArray(o) ? o : [o]) {
      if (x === null || typeof x !== 'object') continue;
      for (const y of [x, x.playerResponse]) if (y !== null && typeof y === 'object') for (const k of PLAN) if (k in y) delete y[k];
    }
    return o;
  };
  const parse = JSON.parse;
  JSON.parse = new Proxy(parse, { apply: (f, self, a) => clean(Reflect.apply(f, self, a)) });
  Response.prototype.json = new Proxy(Response.prototype.json, { apply: (f, self, a) => Reflect.apply(f, self, a).then(clean) });
  let first;
  try { Object.defineProperty(window, 'ytInitialPlayerResponse', { configurable: true, get: () => first, set: v => { first = clean(v); } }); } catch { } // Already fixed by the page.

  let quiet = null; // The ad plays in the same player as the video, so its sound comes back afterwards.
  setInterval(() => {
    const player = document.querySelector('.html5-video-player.ad-showing, .html5-video-player.ad-interrupting');
    if (!player) { if (quiet) { quiet.video.muted = quiet.muted; quiet = null; } return; }
    player.querySelector('.ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-skip-ad-button')?.click();
    const video = player.querySelector('video');
    if (video && Number.isFinite(video.duration) && video.duration > 0.5) { quiet ??= { video, muted: video.muted }; video.muted = true; video.currentTime = video.duration - 0.1; }
  }, 300);
})();
