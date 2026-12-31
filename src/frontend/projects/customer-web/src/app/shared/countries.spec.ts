import { countries, homeCountry, joinPhone, splitPhone } from './countries';

describe('countries', () => {
  it('Codes_are_unique_ISO_alpha2_and_Tunisia_comes_first', () => {
    const codes = countries.map((c) => c.code);

    expect(new Set(codes).size).toBe(codes.length);
    expect(codes.every((code) => /^[A-Z]{2}$/.test(code))).toBe(true);
    expect(countries.every((c) => /^[1-9][0-9]{0,5}$/.test(c.dial))).toBe(true);
    expect(countries[0]).toEqual({ code: 'TN', name: 'Tunisia', dial: '216' });
    expect(homeCountry).toBe('TN');
    const rest = countries.slice(1).map((c) => c.name);
    expect(rest).toEqual([...rest].sort((a, b) => a.localeCompare(b, 'en')));
  });

  it('Split_uses_the_longest_dial_code', () => {
    expect(splitPhone('+21620123456')).toEqual({ country: 'TN', national: '20123456' });
    expect(splitPhone('+12425551234')).toEqual({ country: 'BS', national: '5551234' }); // +1 242, not +1
    expect(splitPhone('+441481123456')).toEqual({ country: 'GG', national: '123456' }); // +44 1481, not +44
    expect(splitPhone('+447700900123')).toEqual({ country: 'GB', national: '7700900123' });
  });

  it('Split_prefers_the_usual_or_the_given_country_for_a_shared_code', () => {
    expect(splitPhone('+12025550123')?.country).toBe('US');
    expect(splitPhone('+12025550123', 'CA')?.country).toBe('CA');
    expect(splitPhone('+79161234567')?.country).toBe('RU');
  });

  it('Split_returns_null_for_anything_not_E164', () => {
    expect(splitPhone('020123456')).toBeNull();
    expect(splitPhone('')).toBeNull();
    expect(splitPhone(null)).toBeNull();
  });

  it('Join_builds_E164_and_drops_separators_and_the_trunk_zero', () => {
    expect(joinPhone('TN', '20 123 456')).toBe('+21620123456');
    expect(joinPhone('GB', '07700 900-123')).toBe('+447700900123');
    expect(joinPhone('IT', '06 1234 5678')).toBe('+390612345678'); // Italy keeps its leading 0
    expect(joinPhone('TN', '  ')).toBeNull();
    expect(joinPhone('TN', null)).toBeNull();
  });

  it('Join_and_split_round_trip', () => {
    for (const country of ['TN', 'FR', 'DE', 'AE', 'US']) {
      const phone = joinPhone(country, '612345678')!;
      expect(splitPhone(phone, country)).toEqual({ country, national: '612345678' });
    }
  });
});
