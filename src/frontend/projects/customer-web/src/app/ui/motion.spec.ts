import { motionProfile } from './motion';

describe('motionProfile', () => {
  const original = window.matchMedia;

  function stubMatchMedia(matching: readonly string[], withEvents = true): void {
    window.matchMedia = (query: string) =>
      ({
        matches: matching.includes(query),
        media: query,
        ...(withEvents ? { addEventListener: () => undefined } : {}),
      }) as unknown as MediaQueryList;
  }

  afterEach(() => {
    window.matchMedia = original;
  });

  it('gives no motion where matchMedia is missing', () => {
    window.matchMedia = undefined as unknown as typeof window.matchMedia;
    expect(motionProfile().reduced).toBe(true);
  });

  it('gives no motion where matchMedia cannot report changes', () => {
    stubMatchMedia([], false);
    expect(motionProfile().reduced).toBe(true);
  });

  it('follows prefers-reduced-motion', () => {
    stubMatchMedia(['(prefers-reduced-motion: reduce)']);
    expect(motionProfile().reduced).toBe(true);
  });

  it('gives the full set on a wide window with a fine pointer', () => {
    stubMatchMedia([]);
    expect(motionProfile()).toEqual({ reduced: false, lite: false, saveData: false });
  });

  it('gives the lighter set on phones and coarse pointers', () => {
    stubMatchMedia(['(max-width: 767.98px), (pointer: coarse)']);
    expect(motionProfile()).toEqual({ reduced: false, lite: true, saveData: false });
  });
});
