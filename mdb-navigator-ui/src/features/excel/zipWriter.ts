import { crc32Update } from './crc32';

// Just enough of the zip format to write an Office file: each entry deflated, its sizes and CRC in the local header (no
// data descriptor), then the directory. No zip64: Excel's row and column limits keep a workbook far below 4 GB.

export interface ZipInput { name: string; chunks: Uint8Array[] }

const MAX_UINT32 = 0xffffffff;
const VERSION = 20;
const UTF8_NAMES = 0x0800;
const DEFLATE = 8;

function record(length: number, write: (view: DataView) => void): Uint8Array {
  const bytes = new Uint8Array(length);
  write(new DataView(bytes.buffer));
  return bytes;
}

function checked(value: number): number {
  if (value > MAX_UINT32) {
    throw new Error('The workbook is over 4 GB.');
  }
  return value;
}

// The fields that the local header and the directory record share, from "version needed" to the name's length.
function writeCommon(view: DataView, at: number, time: number, date: number, crc: number, compressed: number, size: number, nameLength: number) {
  view.setUint16(at, VERSION, true);
  view.setUint16(at + 2, UTF8_NAMES, true);
  view.setUint16(at + 4, DEFLATE, true);
  view.setUint16(at + 6, time, true);
  view.setUint16(at + 8, date, true);
  view.setUint32(at + 10, crc, true);
  view.setUint32(at + 14, compressed, true);
  view.setUint32(at + 18, size, true);
  view.setUint16(at + 22, nameLength, true);
}

// A zip archive of the entries, deflated. at: the time written into the entries.
export async function writeZip(entries: ZipInput[], at: Date): Promise<Blob> {
  // DOS time and date, in local time: two-second steps, years from 1980.
  const time = (at.getHours() << 11) | (at.getMinutes() << 5) | (at.getSeconds() >> 1);
  const date = ((at.getFullYear() - 1980) << 9) | ((at.getMonth() + 1) << 5) | at.getDate();
  const encoder = new TextEncoder();
  const parts: BlobPart[] = [];
  const directory: Uint8Array[] = [];
  let offset = 0;

  for (const entry of entries) {
    const name = encoder.encode(entry.name);
    let crc = 0;
    let size = 0;
    for (const chunk of entry.chunks) {
      crc = crc32Update(crc, chunk);
      size += chunk.length;
    }
    const stream = new Blob(entry.chunks as BlobPart[]).stream().pipeThrough(new CompressionStream('deflate-raw'));
    const data = await new Response(stream).blob();
    checked(size);
    checked(data.size);

    const local = record(30, view => {
      view.setUint32(0, 0x04034b50, true);
      writeCommon(view, 4, time, date, crc, data.size, size, name.length);
    });
    const central = record(46, view => {
      view.setUint32(0, 0x02014b50, true);
      view.setUint16(4, VERSION, true);
      writeCommon(view, 6, time, date, crc, data.size, size, name.length);
      view.setUint32(42, checked(offset), true);
    });
    parts.push(local as BlobPart, name as BlobPart, data);
    directory.push(central, name);
    offset += local.length + name.length + data.size;
  }

  const directorySize = directory.reduce((sum, part) => sum + part.length, 0);
  const end = record(22, view => {
    view.setUint32(0, 0x06054b50, true);
    view.setUint16(8, entries.length, true);
    view.setUint16(10, entries.length, true);
    view.setUint32(12, checked(directorySize), true);
    view.setUint32(16, checked(offset), true);
  });
  return new Blob([...parts, ...(directory as BlobPart[]), end as BlobPart]);
}
