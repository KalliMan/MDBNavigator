import { describe, expect, it } from 'vitest';
import { CellValue } from '../../models/databaseCommand/result/cellValue';
import { DbTypeCategory } from '../../models/databaseCommand/result/dbTypeCategory';
import { fullTotals, quickTotals, TotalsInput } from './selectionTotals';

const column = (category: DbTypeCategory, typeName: string = category) => ({ category, typeName });

// All of the rows and columns, selected.
function all(rows: CellValue[][], columns: TotalsInput['columns']): TotalsInput {
  return {
    range: { top: 0, bottom: rows.length - 1, left: 0, right: columns.length - 1 },
    columns,
    getRow: index => rows[index],
  };
}

// One column with these values.
function one(values: CellValue[], category: DbTypeCategory = 'Number'): TotalsInput {
  return all(values.map(value => [value]), [column(category)]);
}

describe('sum', () => {
  it('is exact beyond what a double holds', () => {
    expect(quickTotals(one(['9007199254740993', 1])).sum).toBe('9,007,199,254,740,994');
  });

  it('is exact for decimal fractions', () => {
    expect(quickTotals(one([0.1, 0.2])).sum).toBe('0.3');
  });

  it('keeps the largest scale', () => {
    expect(quickTotals(one(['10.00', '10.00'])).sum).toBe('20.00');
    // A longer fraction that comes later rescales what is there.
    expect(quickTotals(one([1, '0.5', '0.125', 2])).sum).toBe('3.625');
  });

  it('handles negative values', () => {
    expect(quickTotals(one([-5, '2.5', '-0.75'])).sum).toBe('-3.25');
    expect(quickTotals(one(['-1234567', 0])).sum).toBe('-1,234,567');
  });

  it('reads the exponents that JavaScript writes', () => {
    expect(quickTotals(one([1e-7, 1])).sum).toBe('1.0000001');
    expect(quickTotals(one([1e21, 1])).sum).toBe('1,000,000,000,000,000,000,001');
  });

  it('writes a very long number as a double does', () => {
    expect(quickTotals(one([1e300])).sum).toBe('1e+300');
    expect(quickTotals(one(['1'.repeat(40)])).sum).toBe('1,111,111,111,111,111,111,111,111,111,111,111,111,111');
    expect(quickTotals(one(['1'.repeat(41)])).sum).toBe('1.111111111111111e+40');
  });

  it('gives what JavaScript gives when there is a NaN or an infinity', () => {
    expect(quickTotals(one([1, 'NaN']))).toEqual({ sum: 'NaN', average: 'NaN' });
    expect(quickTotals(one([1, 'Infinity']))).toEqual({ sum: 'Infinity', average: 'Infinity' });
    expect(quickTotals(one(['-Infinity', 5]))).toEqual({ sum: '-Infinity', average: '-Infinity' });
    expect(quickTotals(one(['Infinity', '-Infinity']))).toEqual({ sum: 'NaN', average: 'NaN' });
  });

  it('uses number columns only, and skips what is not a number in them', () => {
    const input = all(
      [[1, '100'], ['abc', '200'], ['', '300'], [true, '400'], ['.', '500'], [2, '600']],
      [column('Number'), column('Text')],
    );
    expect(quickTotals(input)).toEqual({ sum: '3', average: '1.5' });
  });

  it('is null without numbers', () => {
    expect(quickTotals(one(['1', '2'], 'Text'))).toEqual({ sum: null, average: null });
    expect(quickTotals(one([null, null]))).toEqual({ sum: null, average: null });
  });
});

describe('average', () => {
  it('is rounded to four decimals more than the sum, without zeros at the end', () => {
    expect(quickTotals(one([50, 117, 130, 169, 62])).average).toBe('105.6');
    expect(quickTotals(one([1, 0, 0])).average).toBe('0.3333');
    expect(quickTotals(one([2, 0, 0])).average).toBe('0.6667');
    expect(quickTotals(one(['0.01', 0, 0])).average).toBe('0.003333');
    expect(quickTotals(one([4, 4])).average).toBe('4');
  });

  it('rounds half away from zero', () => {
    // 1 / 32 = 0.03125
    const values = [1, ...Array<number>(31).fill(0)];
    expect(quickTotals(one(values)).average).toBe('0.0313');
    expect(quickTotals(one(values.map(v => -v))).average).toBe('-0.0313');
  });

  it('has no minus on a zero', () => {
    expect(quickTotals(one([-1, ...Array<number>(29999).fill(0)])).average).toBe('0');
  });
});

describe('median', () => {
  it('is the middle value as it is for an odd number of them', () => {
    expect(fullTotals(one(['3.50', '1.00', '4.50'])).median).toBe('3.50');
  });

  it('is the exact half of the two middle ones for an even number', () => {
    expect(fullTotals(one([4, 1, 3, 2])).median).toBe('2.5');
    expect(fullTotals(one(['1.00', '3.00'])).median).toBe('2');
    expect(fullTotals(one(['0.1', '0.2'])).median).toBe('0.15');
    expect(fullTotals(one(['-3', '-4'])).median).toBe('-3.5');
  });

  it('orders values that a double cannot tell apart', () => {
    expect(fullTotals(one(['9007199254740995', '9007199254740993', '9007199254740994'])).median).toBe('9,007,199,254,740,994');
    expect(fullTotals(one(['9007199254740993', '9007199254740992'])).median).toBe('9,007,199,254,740,992.5');
  });

  it('lets JavaScript decide beside a NaN or an infinity', () => {
    // NaN is the largest, as in PostgreSQL.
    expect(fullTotals(one(['NaN', 1, 2])).median).toBe('2');
    expect(fullTotals(one(['NaN', 1])).median).toBe('NaN');
    expect(fullTotals(one(['Infinity', 1])).median).toBe('Infinity');
    expect(fullTotals(one(['Infinity', '-Infinity'])).median).toBe('NaN');
  });
});

describe('floats', () => {
  it('are added without the noise of a double', () => {
    expect(quickTotals(one([0.1, 0.2]))).toEqual({ sum: '0.3', average: '0.15' });
  });

  it('have their sum and average rounded to 15 significant digits', () => {
    expect(quickTotals(one([1 / 3, 1 / 3]))).toEqual({ sum: '0.666666666666667', average: '0.333333333333333' });
    expect(quickTotals(one([1234567.125, 0.1, 0.2]))).toEqual({ sum: '1,234,567.425', average: '411,522.475' });
  });

  it('are written without an exponent after rounding', () => {
    expect(quickTotals(one([1.5e-7, 1.5e-7])).sum).toBe('0.0000003');
    expect(quickTotals(one([1e21, 0.5])).sum).toBe('1,000,000,000,000,000,000,000');
    expect(quickTotals(one([1e300, 0.5])).sum).toBe('1e+300');
  });

  it('have a median of two values rounded, and keep their own values as they are', () => {
    // The exact half of 0.3333333333333333 and 0.6666666666666666 is 0.49999999999999995.
    expect(fullTotals(one([1 / 3, 2 / 3])).median).toBe('0.5');
    expect(fullTotals(one([1 / 3, 2 / 3, 1 / 3]))).toMatchObject({
      median: '0.3333333333333333', minimum: '0.3333333333333333', maximum: '0.6666666666666666',
    });
  });

  it('give the same sum and average on a click', () => {
    expect(fullTotals(one([1 / 3, 1 / 3]))).toMatchObject({ sum: '0.666666666666667', average: '0.333333333333333' });
  });

  it('leave text and whole numbers exact', () => {
    expect(fullTotals(one(['0.12345678901234567890', '0.1']))).toMatchObject({
      sum: '0.22345678901234567890', average: '0.11172839450617283945', median: '0.11172839450617283945',
    });
    expect(quickTotals(one([Number.MAX_SAFE_INTEGER, Number.MAX_SAFE_INTEGER])).sum).toBe('18,014,398,509,481,982');
  });

  it('round a selection that mixes them with text', () => {
    expect(quickTotals(one(['0.12345678901234567890', 0.5])).sum).toBe('0.623456789012346');
  });
});

describe('fullTotals', () => {
  it('counts values, NULLs and different values', () => {
    const input = all(
      [[1, '1'], [null, 'a'], [2]],
      [column('Number'), column('Text')],
    );
    // 1 and "1" are one text; the short row's missing cell is a NULL.
    expect(fullTotals(input)).toMatchObject({ count: 4, nulls: 2, distinct: 3, sum: '3' });
  });

  it('gives minimum and maximum of the numbers', () => {
    const totals = fullTotals(one(['1000.50', -2, '1e-7', 900]));
    expect(totals.minimum).toBe('-2');
    expect(totals.maximum).toBe('1,000.50');
  });

  it('puts NaN after the infinities', () => {
    const totals = fullTotals(one(['NaN', 'Infinity', 1]));
    expect(totals.minimum).toBe('1');
    expect(totals.maximum).toBe('NaN');
  });

  it('gives minimum and maximum of dates of one type', () => {
    const totals = fullTotals(all(
      [['2026-05-01', '2025-01-31'], [null, '2027-12-01']],
      [column('DateTime', 'date'), column('DateTime', 'date')],
    ));
    expect(totals).toMatchObject({ minimum: '2025-01-31', maximum: '2027-12-01', sum: null, average: null, median: null });
  });

  it('gives none for dates of two types, or a date beside text', () => {
    const rows = [['2026-05-01', '2026-05-01 10:00:00']];
    expect(fullTotals(all(rows, [column('DateTime', 'date'), column('DateTime', 'timestamp')])))
      .toMatchObject({ minimum: null, maximum: null });
    expect(fullTotals(all(rows, [column('DateTime', 'date'), column('Text')])))
      .toMatchObject({ minimum: null, maximum: null });
  });

  it('gives minimum and maximum of the numbers beside other columns', () => {
    const totals = fullTotals(all([['2026-05-01', 7]], [column('DateTime'), column('Number')]));
    expect(totals).toMatchObject({ minimum: '7', maximum: '7', median: '7' });
  });

  it('only counts text', () => {
    expect(fullTotals(one(['b', 'a', 'b', null], 'Text'))).toEqual({
      count: 3, distinct: 2, nulls: 1, sum: null, average: null, minimum: null, maximum: null, median: null,
    });
  });

  it('takes the selected rectangle in the rows the grid shows', () => {
    const rows = [[1, 10], [2, 20], [3, 30]];
    const view = [2, 0, 1];
    const input: TotalsInput = {
      range: { top: 0, bottom: 1, left: 1, right: 1 },
      columns: [column('Number'), column('Number')],
      getRow: index => rows[view[index]],
    };
    expect(quickTotals(input).sum).toBe('40');
    expect(fullTotals(input)).toMatchObject({ count: 2, minimum: '10', maximum: '30', median: '20' });
  });
});
