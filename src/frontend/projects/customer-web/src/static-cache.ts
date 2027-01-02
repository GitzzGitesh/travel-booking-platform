/**
 * How long browsers may keep a built file (its path inside the browser folder, with either separator). Only a file whose
 * name carries its version is kept for a year; a picture, icon or font replaced under the same name shows within a day.
 */
export function cacheControl(path: string): string {
  const file = path.replaceAll('\\', '/').replace(/^\//, '');
  if (file === 'errors/500.html') {
    return 'no-store'; // a changed contact or a fixed page shows at once (F-91)
  }
  if (file.endsWith('.html')) {
    return 'no-cache';
  }
  // The build's own output: main-RGUQ6WW6.js, chunk-CEcxUqPF.js, styles-6DEMK467.css, media/…-HASH.woff2.
  return /^(media\/.+|[^/]+)-[\w-]{8}\.\w+$/.test(file) && /^media\/|\.(js|css)$/.test(file)
    ? 'public, max-age=31536000, immutable'
    : 'public, max-age=86400';
}
