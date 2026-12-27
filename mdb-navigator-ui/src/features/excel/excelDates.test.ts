import { describe, expect, it } from 'vitest';
import { dateKindOfFormat, serialToText, type DateKind } from './excelDates';

describe('dateKindOfFormat', () => {
  it('knows the built-in formats by their ids', () => {
    const kinds: [number[], DateKind | null][] = [
      [[14, 15, 16, 17, 27, 28, 29, 30, 31, 34, 35, 36, 50, 51, 52, 53, 54, 55, 56, 57, 58], 'date'],
      [[18, 19, 20, 21, 32, 33, 45, 46, 47], 'time'],
      [[22], 'dateTime'],
      [[0, 1, 2, 9, 10, 11, 13, 23, 26, 37, 44, 48, 49, 59, 164], null],
    ];
    for (const [ids, kind] of kinds) {
      for (const id of ids) {
        expect(dateKindOfFormat(id, null), `format ${id}`).toBe(kind);
      }
    }
  });

  it('reads a format code, which wins over the id', () => {
    const codes: [string, DateKind | null][] = [
      ['yyyy-mm-dd', 'date'],
      ['m/d/yy h:mm', 'dateTime'],
      ['[$-409]d\\-mmm\\-yy;@', 'date'],
      ['mm:ss', 'time'],
      ['[h]:mm:ss', 'time'],
      ['[MM]', 'time'],
      ['h:mm AM/PM', 'time'],
      ['mmmm', 'date'],
      ['0.00', null],
      ['#,##0 "min"', null],
      ['General', null],
      ['0.00E+00', null],
      ['[Red]0.00', null],
      ['"day" 0', null],
      ['0 \\d', null],
      ['0_d*s', null],
      ['0;"a;b"d', null],
    ];
    for (const [code, kind] of codes) {
      expect(dateKindOfFormat(14, code), code).toBe(kind);
    }
  });
});

describe('serialToText', () => {
  it('writes dates of the 1900 system, the leap day that never was included', () => {
    expect(serialToText(1, 'date', false)).toBe('1900-01-01');
    expect(serialToText(59, 'date', false)).toBe('1900-02-28');
    expect(serialToText(60, 'date', false)).toBe('1900-02-28');
    expect(serialToText(60.5, 'dateTime', false)).toBe('1900-02-28 12:00:00');
    expect(serialToText(61, 'date', false)).toBe('1900-03-01');
    expect(serialToText(45000, 'date', false)).toBe('2023-03-15');
  });

  it('writes the time of a date and time, with milliseconds only when there are some', () => {
    expect(serialToText(45000.5, 'dateTime', false)).toBe('2023-03-15 12:00:00');
    expect(serialToText(45000 + 1234 / 86_400_000, 'dateTime', false)).toBe('2023-03-15 00:00:01.234');
    expect(serialToText(45000.999999999, 'dateTime', false)).toBe('2023-03-16 00:00:00');
    expect(serialToText(45000.75, 'date', false)).toBe('2023-03-15');
  });

  it('writes a time with all its hours', () => {
    expect(serialToText(0.5, 'time', false)).toBe('12:00:00');
    expect(serialToText(1.5, 'time', false)).toBe('36:00:00');
    expect(serialToText(0.5 + 5 / 86_400_000, 'time', true)).toBe('12:00:00.005');
  });

  it('counts from 1904 in the 1904 system', () => {
    expect(serialToText(0, 'date', true)).toBe('1904-01-01');
    expect(serialToText(60, 'date', true)).toBe('1904-03-01');
    expect(serialToText(43538, 'date', true)).toBe('2023-03-15');
  });

  it('is null outside the years a date has', () => {
    expect(serialToText(-1, 'date', false)).toBeNull();
    expect(serialToText(2_958_465, 'date', false)).toBe('9999-12-31');
    expect(serialToText(2_958_466, 'date', false)).toBeNull();
    expect(serialToText(1e300, 'dateTime', false)).toBeNull();
    expect(serialToText(NaN, 'time', false)).toBeNull();
  });
});
