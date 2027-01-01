import { countedText } from './count-up';

describe('countedText', () => {
  it.each([
    ['€312.40', 1, '€312.40'],
    ['€312.40', 0.1, '€31.24'],
    ['€312.40', 0, '€0.00'],
    ['€1,312.40', 0.5, '€656.20'],
    ['TND 1,312.400', 0.001, 'TND 1.312'],
    ['TND 151.000', 0, 'TND 0.000'],
    ['312,40 €', 0.5, '156,20 €'],
  ])('Counts_%s_to_%s_of_its_value', (text, share, expected) => {
    expect(countedText(text, share)).toBe(expected);
  });
});
