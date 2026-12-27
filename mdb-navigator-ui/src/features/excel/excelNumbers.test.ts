import { describe, expect, it } from 'vitest';
import { numberText } from './excelNumbers';

describe('numberText', () => {
  it('is the shortest decimal text, without an exponent', () => {
    const cases: [string, string][] = [
      ['1.1000000000000001', '1.1'],
      ['1E-7', '0.0000001'],
      ['1.2345678901234567E+19', '12345678901234567000'],
      ['0', '0'],
      ['-0', '0'],
      ['100', '100'],
      ['1E+21', '1000000000000000000000'],
      ['1.5E-10', '0.00000000015'],
      ['-1.25E+22', '-12500000000000000000000'],
      ['-2.5E-8', '-0.000000025'],
    ];
    for (const [raw, expected] of cases) {
      expect(numberText(raw), raw).toBe(expected);
    }
  });

  it('keeps text that is not a finite number', () => {
    for (const raw of ['abc', '', ' ', 'NaN', 'Infinity', '1E+999']) {
      expect(numberText(raw), raw).toBe(raw);
    }
  });
});
