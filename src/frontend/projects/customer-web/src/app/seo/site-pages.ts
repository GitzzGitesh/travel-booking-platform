import { landingRoutes } from '../home/landing-routes';

/** The pages offered to search engines: the public, finished ones. The legal drafts stay out until counsel's texts (Q25). */
export const sitePages: readonly string[] = [
  '/',
  '/hotels',
  '/help',
  ...landingRoutes.map((route) => `/flights/${route.slug}`),
];

/** Without a public origin nothing may be crawled: a staging or test site is never indexed (F-145). */
export function robotsTxt(origin: string | null): string {
  return origin
    ? `User-agent: *\nDisallow: /booking/\nDisallow: /trips\nSitemap: ${origin}/sitemap.xml\n`
    : 'User-agent: *\nDisallow: /\n';
}

const xmlEntities: Record<string, string> = {
  '&': '&amp;',
  '<': '&lt;',
  '>': '&gt;',
  '"': '&quot;',
  "'": '&apos;',
};

/** Null without a public origin: a sitemap needs absolute addresses. */
export function sitemapXml(
  origin: string | null,
  pages: readonly string[] = sitePages,
): string | null {
  if (!origin) {
    return null;
  }
  const urls = pages.map(
    (page) =>
      `  <url><loc>${(origin + page).replace(/[&<>"']/g, (c) => xmlEntities[c])}</loc></url>`,
  );
  return `<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n${urls.join('\n')}\n</urlset>\n`;
}
