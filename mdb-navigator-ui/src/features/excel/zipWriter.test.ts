import { describe, expect, it } from 'vitest';
import { crc32Update } from './crc32';
import { entryText, readZipDirectory } from './zipReader';
import { writeZip } from './zipWriter';

const encode = (text: string) => new TextEncoder().encode(text);
const at = new Date(2026, 11, 26, 14, 30, 8);

describe('writeZip', () => {
  it('writes entries that the reader gives back, deflated, with their sizes', async () => {
    const long = 'row after row. '.repeat(5000);
    const zip = await writeZip([
      { name: 'a.txt', chunks: [encode('first '), encode('second')] },
      { name: 'folder/дълъг 🙂.xml', chunks: [encode(long)] },
      { name: 'empty', chunks: [] },
    ], at);

    const directory = await readZipDirectory(zip);
    expect([...directory.keys()]).toEqual(['a.txt', 'folder/дълъг 🙂.xml', 'empty']);
    const first = directory.get('a.txt')!;
    expect(first).toMatchObject({ method: 8, size: 12, encrypted: false });
    expect(await entryText(zip, first, 1000)).toBe('first second');
    const second = directory.get('folder/дълъг 🙂.xml')!;
    expect(second.compressedSize).toBeLessThan(second.size);
    expect(await entryText(zip, second, 1_000_000)).toBe(long);
    expect(await entryText(zip, directory.get('empty')!, 10)).toBe('');
  });

  it('writes the CRC, the sizes, the UTF-8 flag and the time into the local header', async () => {
    const zip = await writeZip([{ name: 'a.txt', chunks: [encode('123456789')] }], at);
    const view = new DataView(await zip.arrayBuffer());
    const entry = (await readZipDirectory(zip)).get('a.txt')!;

    expect(view.getUint16(4, true)).toBe(20);
    expect(view.getUint16(6, true)).toBe(0x0800);
    expect(view.getUint16(10, true)).toBe((14 << 11) | (30 << 5) | 4);
    expect(view.getUint16(12, true)).toBe(((2026 - 1980) << 9) | (12 << 5) | 26);
    expect(view.getUint32(14, true)).toBe(crc32Update(0, encode('123456789')));
    expect(view.getUint32(18, true)).toBe(entry.compressedSize);
    expect(view.getUint32(22, true)).toBe(9);
  });
});
