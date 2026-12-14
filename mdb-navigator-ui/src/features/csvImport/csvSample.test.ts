import { describe, expect, it } from 'vitest';
import { SAMPLE_BYTES } from '../../models/csvImport/csvImportLimits';
import { cutAfterLastLineBreak, formatBytes, readSample } from './csvSample';

const bytes = (text: string) => new TextEncoder().encode(text);

describe('cutAfterLastLineBreak', () => {
  it('is -1 without a line break', () => {
    expect(cutAfterLastLineBreak(bytes('a,b,c'))).toBe(-1);
    expect(cutAfterLastLineBreak(new Uint8Array(0))).toBe(-1);
  });

  it('cuts after a line break at the very end', () => {
    expect(cutAfterLastLineBreak(bytes('a,b\n'))).toBe(4);
  });

  it('cuts after the last line break in the middle', () => {
    expect(cutAfterLastLineBreak(bytes('a,b\nc,d\ne,'))).toBe(8);
  });

  it('keeps a multi-byte character after the break out of the cut', () => {
    // "é" is two bytes (0xC3 0xA9); the cut falls before it, never inside it.
    const text = bytes('a\né');
    expect(cutAfterLastLineBreak(text)).toBe(2);
    expect(new TextDecoder('utf-8', { fatal: true }).decode(text.subarray(0, 2))).toBe('a\n');
  });

  it('works after a multi-byte character', () => {
    expect(cutAfterLastLineBreak(bytes('é\nx'))).toBe(3);
  });
});

describe('readSample', () => {
  it('takes a small file whole', async () => {
    const file = new File(['a,b\n1,2\n'], 'small.csv');
    const result = await readSample(file);
    expect(result).toEqual({ sample: file, isWholeFile: true });
  });

  it('takes a file of exactly the sample size whole', async () => {
    const file = new File([new Uint8Array(SAMPLE_BYTES).fill(0x61)], 'edge.csv');
    const result = await readSample(file);
    expect('isWholeFile' in result && result.isWholeFile).toBe(true);
  });

  it('cuts a large file after its last line break', async () => {
    const line = 'x'.repeat(99) + '\n';
    const lines = Math.ceil(SAMPLE_BYTES / line.length) + 10;
    const file = new File([line.repeat(lines)], 'big.csv');
    const result = await readSample(file);
    if (!('sample' in result)) {
      throw new Error('expected a sample');
    }
    expect(result.isWholeFile).toBe(false);
    expect(result.sample.size).toBeLessThanOrEqual(SAMPLE_BYTES);
    expect(result.sample.size % line.length).toBe(0);
  });

  it('refuses a large file whose first line is longer than the sample', async () => {
    const file = new File([new Uint8Array(SAMPLE_BYTES + 10).fill(0x61)], 'wide.csv');
    const result = await readSample(file);
    expect(result).toEqual({ error: "The first line is longer than 1 MB, so this doesn't look like a CSV file." });
  });
});

describe('formatBytes', () => {
  it('writes bytes, KB and MB', () => {
    expect(formatBytes(0)).toBe('0 B');
    expect(formatBytes(512)).toBe('512 B');
    expect(formatBytes(1024)).toBe('1 KB');
    expect(formatBytes(812 * 1024)).toBe('812 KB');
    expect(formatBytes(1024 * 1024)).toBe('1.0 MB');
    expect(formatBytes(12.4 * 1024 * 1024)).toBe('12.4 MB');
    expect(formatBytes(100 * 1024 * 1024)).toBe('100.0 MB');
  });

  it('moves to MB instead of showing 1024 KB', () => {
    expect(formatBytes(1024 * 1024 - 1)).toBe('1.0 MB');
  });

  it('writes GB for very large sizes', () => {
    expect(formatBytes(2 * 1024 * 1024 * 1024)).toBe('2.0 GB');
  });
});
