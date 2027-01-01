/*
 * Decides, before the first paint, whether the home page opens with its intro (ui/cinematic-intro.ts, ADR 0055): only a
 * plain "/" at the start of a browser session, never under reduced motion or Save-Data. It is a small blocking file, not
 * an inline script, so a strict script-src allows it, and the page never flashes before the intro covers it. It also
 * owns the way out: any click, key, wheel or swipe, and 5.5 seconds once it plays, whatever happens to the app.
 */
(function () {
  var root = document.documentElement;
  var key = 'ahlan.intro.v2';
  var longest = 5500;
  try {
    if (
      location.pathname !== '/' ||
      location.search ||
      location.hash ||
      !matchMedia('(prefers-reduced-motion: no-preference)').matches ||
      (navigator.connection && navigator.connection.saveData) ||
      sessionStorage.getItem(key)
    ) {
      return;
    }
  } catch (e) {
    return; // storage refused: treated as a repeat visit
  }

  ['intro-sky-' + (innerWidth > 900 ? 2000 : 1280), 'intro-outside'].forEach(function (name) {
    var image = document.createElement('link');
    image.rel = 'preload';
    image.as = 'image';
    image.href = '/images/hero/' + name + '.webp';
    document.head.appendChild(image);
  });

  var ways = ['click', 'keydown', 'wheel', 'touchmove'];
  var options = { capture: true, passive: true };
  function end() {
    if (root.getAttribute('data-intro') !== 'on') return;
    clearTimeout(timer);
    clearTimeout(late);
    ways.forEach(function (way) {
      removeEventListener(way, end, options);
    });
    // "leaving" fades what is left of it in 180ms, already click-through; then it is gone.
    root.setAttribute('data-intro', 'leaving');
    document.dispatchEvent(new Event('ahlan-intro-end'));
    setTimeout(function () {
      root.removeAttribute('data-intro');
    }, 200);
  }
  var timer;
  // The app is slow or broken: the page, never an empty sky. Once the animation plays, it has its full time.
  // Browsers often load a page before showing it (a typed address, a new tab): it waits, covered, and the clock and the
  // session's flag start when it is first seen.
  var late;
  function seen() {
    if (document.visibilityState !== 'visible') return;
    document.removeEventListener('visibilitychange', seen);
    if (root.getAttribute('data-intro') !== 'on') return;
    try {
      if (sessionStorage.getItem(key)) return end();
      sessionStorage.setItem(key, '1');
    } catch (e) {
      return end();
    }
    late = setTimeout(end, 2500);
  }
  document.addEventListener('visibilitychange', seen);
  document.addEventListener(
    'ahlan-intro-playing',
    function () {
      clearTimeout(late);
      if (root.getAttribute('data-intro') === 'on') timer = setTimeout(end, longest);
    },
    { once: true },
  );
  ways.forEach(function (way) {
    addEventListener(way, end, options);
  });
  document.addEventListener('ahlan-intro-finished', end, { once: true });

  root.setAttribute('data-navigated', ''); // the search card's own load motion would play under it (styles.css)
  root.setAttribute('data-intro', 'on');
  seen();
})();
