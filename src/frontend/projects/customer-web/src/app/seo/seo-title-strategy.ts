import { DOCUMENT, Injectable, inject } from '@angular/core';
import { Meta, Title } from '@angular/platform-browser';
import {
  TitleStrategy,
  type ActivatedRouteSnapshot,
  type RouterStateSnapshot,
} from '@angular/router';
import { PUBLIC_ORIGIN } from './public-origin';

/** A public page's search description: a text, or one made from the route (`data.description`). */
export type PageDescription = string | ((route: ActivatedRouteSnapshot) => string);

const openGraph = ['og:title', 'og:description', 'og:type', 'og:site_name', 'og:url'] as const;

/**
 * Every navigation sets the title; a public page (one whose route has a `description`) also gets its description, Open
 * Graph tags and, when the site has a public origin, its canonical address (CUS-25). Every other page has none of them:
 * a booking or a signed-in page is never described to a search engine.
 */
@Injectable({ providedIn: 'root' })
export class SeoTitleStrategy extends TitleStrategy {
  private readonly title = inject(Title);
  private readonly meta = inject(Meta);
  private readonly document = inject(DOCUMENT);
  private readonly origin = inject(PUBLIC_ORIGIN);

  override updateTitle(snapshot: RouterStateSnapshot): void {
    const title = this.buildTitle(snapshot) ?? 'Ahlan Trips';
    this.title.setTitle(title);

    let route = snapshot.root;
    while (route.firstChild) {
      route = route.firstChild;
    }
    const given = route.data['description'] as PageDescription | undefined;
    const description = typeof given === 'function' ? given(route) : given;
    // Never the query: a prefilled or tracked link is the same page.
    const url = this.origin && description ? this.origin + snapshot.url.split(/[?#]/)[0] : null;

    this.set('name', 'description', description);
    const values: Record<(typeof openGraph)[number], string | null | undefined> = {
      'og:title': description && title,
      'og:description': description,
      'og:type': description && 'website',
      'og:site_name': description && 'Ahlan Trips',
      'og:url': url,
    };
    for (const property of openGraph) {
      this.set('property', property, values[property]);
    }
    this.setCanonical(url);
  }

  private set(
    attribute: 'name' | 'property',
    key: string,
    content: string | null | undefined,
  ): void {
    if (content) {
      this.meta.updateTag({ [attribute]: key, content });
    } else {
      this.meta.removeTag(`${attribute}="${key}"`);
    }
  }

  private setCanonical(url: string | null): void {
    const existing = this.document.head.querySelector<HTMLLinkElement>('link[rel="canonical"]');
    if (!url) {
      existing?.remove();
      return;
    }
    const link = existing ?? this.document.createElement('link');
    link.setAttribute('rel', 'canonical');
    link.setAttribute('href', url);
    if (!existing) {
      this.document.head.appendChild(link);
    }
  }
}
