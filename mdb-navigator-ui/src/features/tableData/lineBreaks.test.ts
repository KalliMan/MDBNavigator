import { describe, expect, it } from 'vitest';
import { lineBreakOf, withLineBreak } from './lineBreaks';

// What a textarea makes of a text.
const inTextarea = (text: string) => text.replace(/\r\n|\r/g, '\n');

describe('lineBreaks', () => {
  it.each([
    ['a\r\nb\r\n\r\nc'],
    ['a\nb\n'],
    ['a\rb'],
    ['no line break'],
    [''],
  ])('gives %j back as it was', value => {
    const { lineBreak, mixed } = lineBreakOf(value);

    expect(mixed).toBe(false);
    expect(withLineBreak(inTextarea(value), lineBreak)).toBe(value);
  });

  it('uses the value\'s own line break for one that was typed', () => {
    expect(withLineBreak('a\nb\nnew', lineBreakOf('a\r\nb').lineBreak)).toBe('a\r\nb\r\nnew');
    expect(withLineBreak('a\nnew', lineBreakOf('a').lineBreak)).toBe('a\nnew');
    expect(withLineBreak('new\nrow', lineBreakOf(null).lineBreak)).toBe('new\nrow');
  });

  it('says when a value has more than one kind, and makes them CR LF', () => {
    expect(lineBreakOf('a\r\nb\nc')).toEqual({ lineBreak: '\r\n', mixed: true });
    expect(lineBreakOf('a\rb\nc')).toEqual({ lineBreak: '\r\n', mixed: true });
  });
});
