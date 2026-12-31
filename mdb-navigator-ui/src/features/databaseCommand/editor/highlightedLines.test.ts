import { describe, expect, it } from 'vitest';
import { highlightedLines, textToColour } from './highlightedLines';

describe('highlightedLines', () => {
  it('cuts each line of the text by the lengths of its coloured parts', () => {
    expect(highlightedLines('select 1\n\nfrom t', [
      [{ className: 'mtk6', length: 6 }, { className: 'mtk1', length: 1 }, { className: 'mtk7', length: 1 }],
      [],
      [{ className: 'mtk6', length: 4 }, { className: 'mtk1', length: 2 }],
    ])).toEqual([
      [{ className: 'mtk6', text: 'select' }, { className: 'mtk1', text: ' ' }, { className: 'mtk7', text: '1' }],
      [],
      [{ className: 'mtk6', text: 'from' }, { className: 'mtk1', text: ' t' }],
    ]);
  });

  it('keeps tabs, which are coloured as one blank', () => {
    expect(textToColour('\tx\r\ny')).toBe(' x\ny');
    expect(highlightedLines('\tx\r\ny', [[{ className: 'a', length: 2 }], [{ className: 'b', length: 1 }]]))
      .toEqual([[{ className: 'a', text: '\tx' }], [{ className: 'b', text: 'y' }]]);
  });

  it('gives nothing when the colours are not those of the text', () => {
    expect(highlightedLines('a\nb', [[{ className: 'a', length: 1 }]])).toBeNull();
    expect(highlightedLines('ab', [[{ className: 'a', length: 1 }]])).toBeNull();
    expect(highlightedLines('ab', [[{ className: 'a', length: 3 }]])).toBeNull();
  });
});
