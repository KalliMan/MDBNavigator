import { describe, expect, it } from 'vitest';
import { crc32Update } from './crc32';

const bytes = (text: string) => new TextEncoder().encode(text);

describe('crc32Update', () => {
  it('gives the standard check value', () => {
    expect(crc32Update(0, bytes('123456789'))).toBe(0xcbf43926);
  });

  it('gives the same for bytes fed in pieces', () => {
    expect(crc32Update(crc32Update(0, bytes('1234')), bytes('56789'))).toBe(0xcbf43926);
  });

  it('is 0 for no bytes', () => {
    expect(crc32Update(0, new Uint8Array(0))).toBe(0);
  });
});
