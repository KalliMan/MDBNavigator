// A zip written by hand for the tests: stored (not compressed) unless told otherwise, with a correct directory. The
// CRCs are 0: the reader doesn't check them.

export interface TestZipEntry {
  name: string;
  data: string | Uint8Array;           // for method 8: already deflated
  method?: number;
  flags?: number;
  size?: number;                       // what the directory says the unpacked size is
  localSizesZero?: boolean;            // as with a data descriptor: the local header names no sizes
  localExtra?: number;                 // bytes of extra field in the local header only
}

function record(length: number, write: (view: DataView) => void): Uint8Array {
  const bytes = new Uint8Array(length);
  write(new DataView(bytes.buffer));
  return bytes;
}

export function testZip(entries: TestZipEntry[] | Record<string, string>, comment = ''): Blob {
  const list: TestZipEntry[] = Array.isArray(entries) ? entries : Object.entries(entries).map(([name, data]) => ({ name, data }));
  const encoder = new TextEncoder();
  const parts: Uint8Array[] = [];
  const directory: Uint8Array[] = [];
  let offset = 0;

  for (const entry of list) {
    const name = encoder.encode(entry.name);
    const data = typeof entry.data === 'string' ? encoder.encode(entry.data) : entry.data;
    const method = entry.method ?? 0;
    const size = entry.size ?? data.length;
    const extra = entry.localExtra ?? 0;
    const local = record(30, view => {
      view.setUint32(0, 0x04034b50, true);
      view.setUint16(4, 20, true);
      view.setUint16(6, entry.flags ?? 0, true);
      view.setUint16(8, method, true);
      view.setUint32(18, entry.localSizesZero ? 0 : data.length, true);
      view.setUint32(22, entry.localSizesZero ? 0 : size, true);
      view.setUint16(26, name.length, true);
      view.setUint16(28, extra, true);
    });
    const central = record(46, view => {
      view.setUint32(0, 0x02014b50, true);
      view.setUint16(6, 20, true);
      view.setUint16(8, entry.flags ?? 0, true);
      view.setUint16(10, method, true);
      view.setUint32(20, data.length, true);
      view.setUint32(24, size, true);
      view.setUint16(28, name.length, true);
      view.setUint32(42, offset, true);
    });
    parts.push(local, name, new Uint8Array(extra), data);
    directory.push(central, name);
    offset += local.length + name.length + extra + data.length;
  }

  const directorySize = directory.reduce((sum, p) => sum + p.length, 0);
  const note = encoder.encode(comment);
  const end = record(22, view => {
    view.setUint32(0, 0x06054b50, true);
    view.setUint16(8, list.length, true);
    view.setUint16(10, list.length, true);
    view.setUint32(12, directorySize, true);
    view.setUint32(16, offset, true);
    view.setUint16(20, note.length, true);
  });
  return new Blob([...parts, ...directory, end, note]);
}

export async function deflate(text: string | Uint8Array): Promise<Uint8Array> {
  const bytes = typeof text === 'string' ? new TextEncoder().encode(text) : text;
  const stream = new Blob([bytes]).stream().pipeThrough(new CompressionStream('deflate-raw'));
  return new Uint8Array(await new Response(stream).arrayBuffer());
}
