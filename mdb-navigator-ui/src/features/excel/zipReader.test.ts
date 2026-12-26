import { describe, expect, it } from 'vitest';
import { CANT_READ, ExcelFileError, TOO_LARGE } from './excelFileError';
import { deflate, testZip } from './testing/testZip';
import { entryStream, entryText, readZipDirectory } from './zipReader';

const LIMIT = 1024 * 1024;

async function read(zip: Blob, name: string, maxBytes = LIMIT): Promise<string> {
  const entry = (await readZipDirectory(zip)).get(name);
  if (!entry) {
    throw new Error(`no entry ${name}`);
  }
  return entryText(zip, entry, maxBytes);
}

// The end record is the last 22 bytes of a zip without a comment.
async function withEnd(zip: Blob, write: (view: DataView) => void): Promise<Blob> {
  const bytes = new Uint8Array(await zip.arrayBuffer());
  write(new DataView(bytes.buffer, bytes.length - 22));
  return new Blob([bytes]);
}

describe('readZipDirectory', () => {
  it('reads a stored entry, keyed by the name in lower case without a leading slash', async () => {
    const zip = testZip({ '/XL/Workbook.xml': '<a/>', 'b.txt': 'two' });

    const entries = await readZipDirectory(zip);

    expect([...entries.keys()]).toEqual(['xl/workbook.xml', 'b.txt']);
    expect(await read(zip, 'xl/workbook.xml')).toBe('<a/>');
    expect(await read(zip, 'b.txt')).toBe('two');
  });

  it('reads a deflated entry', async () => {
    const text = 'Здравей 🙂 '.repeat(5000);
    const data = await deflate(text);
    const zip = testZip([{ name: 'a', data, method: 8, size: new TextEncoder().encode(text).length }]);

    expect(await read(zip, 'a')).toBe(text);
  });

  it('takes the sizes from the directory, and the data start from the local header', async () => {
    const zip = testZip([{ name: 'a', data: 'content', localSizesZero: true, localExtra: 9 }]);

    expect(await read(zip, 'a')).toBe('content');
  });

  it('drops a byte order mark', async () => {
    const zip = testZip([{ name: 'a', data: new Uint8Array([0xef, 0xbb, 0xbf, 0x78]) }]);

    expect(await read(zip, 'a')).toBe('x');
  });

  it('finds the end record before a comment', async () => {
    const zip = testZip({ a: 'x' }, 'a comment, PK\u0005\u0006 and all'.repeat(100));

    expect(await read(zip, 'a')).toBe('x');
  });

  it('refuses a file that is not a zip', async () => {
    for (const file of [new Blob(['just text, long enough to hold an end record']), new Blob([])]) {
      await expect(readZipDirectory(file)).rejects.toThrow(new ExcelFileError(CANT_READ));
    }
  });

  it('refuses a directory outside the file', async () => {
    const zip = await withEnd(testZip({ a: 'x' }), view => view.setUint32(16, 1_000_000, true));

    await expect(readZipDirectory(zip)).rejects.toThrow(CANT_READ);
  });

  it('refuses zip64', async () => {
    for (const zip of [
      await withEnd(testZip({ a: 'x' }), view => view.setUint16(10, 0xffff, true)),
      await withEnd(testZip({ a: 'x' }), view => view.setUint32(16, 0xffffffff, true)),
      testZip([{ name: 'a', data: 'x', size: 0xffffffff }]),
    ]) {
      await expect(readZipDirectory(zip)).rejects.toThrow(TOO_LARGE);
    }
  });
});

describe('entryStream', () => {
  it('refuses an encrypted entry and another compression method', async () => {
    await expect(read(testZip([{ name: 'a', data: 'x', flags: 1 }]), 'a')).rejects.toThrow(CANT_READ);
    await expect(read(testZip([{ name: 'a', data: 'x', method: 12 }]), 'a')).rejects.toThrow(CANT_READ);
  });

  it('refuses broken compressed data', async () => {
    const zip = testZip([{ name: 'a', data: new Uint8Array([0xff, 0xff, 0xff, 0xff]), method: 8, size: 10 }]);

    await expect(read(zip, 'a')).rejects.toThrow(new ExcelFileError(CANT_READ));
  });

  it('refuses an entry that the directory says is above the limit', async () => {
    const zip = testZip({ a: '12345' });

    await expect(read(zip, 'a', 4)).rejects.toThrow(TOO_LARGE);
    expect(await read(zip, 'a', 5)).toBe('12345');
  });

  it('refuses an entry that lies about its size', async () => {
    const data = await deflate('x'.repeat(100_000));
    const zip = testZip([{ name: 'a', data, method: 8, size: 10 }]);

    await expect(read(zip, 'a', 1000)).rejects.toThrow(new ExcelFileError(TOO_LARGE));
  });

  it('can be cancelled', async () => {
    const zip = testZip({ a: 'x' });
    const entry = (await readZipDirectory(zip)).get('a')!;

    await expect(entryStream(zip, entry, LIMIT).cancel()).resolves.toBeUndefined();
  });
});
