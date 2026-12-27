import { CANT_READ, ExcelFileError, TOO_LARGE } from './excelFileError';

// Just enough of the zip format to read an Office file: the directory at the end, then one entry at a time, streamed.
// Only slices of the file are read, so its size costs no memory. CRCs are not checked: a damaged part shows as
// unreadable XML or as an error of the decompression.

export interface ZipEntry { name: string; method: number; compressedSize: number; size: number; headerOffset: number; encrypted: boolean }

const END_SIGNATURE = 0x06054b50;
const DIRECTORY_SIGNATURE = 0x02014b50;
const LOCAL_SIGNATURE = 0x04034b50;
const END_BYTES = 22;
const DIRECTORY_BYTES = 46;
const LOCAL_BYTES = 30;
const MAX_COMMENT_BYTES = 0xffff;

async function sliceBytes(file: Blob, start: number, end: number): Promise<Uint8Array> {
  return new Uint8Array(await file.slice(start, end).arrayBuffer());
}

function viewOf(bytes: Uint8Array): DataView {
  return new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
}

// The end record is followed only by its comment, whose length it names: that tells it from the same bytes inside one.
function findEnd(tail: Uint8Array): number {
  const view = viewOf(tail);
  for (let i = tail.length - END_BYTES; i >= 0; i--) {
    if (view.getUint32(i, true) === END_SIGNATURE && i + END_BYTES + view.getUint16(i + 20, true) === tail.length) {
      return i;
    }
  }
  return -1;
}

// Reads the zip's directory at the end of the file. Keys are the entry names in lower case, without a leading "/".
export async function readZipDirectory(file: Blob): Promise<Map<string, ZipEntry>> {
  const tailStart = Math.max(0, file.size - END_BYTES - MAX_COMMENT_BYTES);
  const tail = await sliceBytes(file, tailStart, file.size);
  const end = findEnd(tail);
  if (end === -1) {
    throw new ExcelFileError(CANT_READ);
  }
  const endView = viewOf(tail);
  const count = endView.getUint16(end + 10, true);
  const directorySize = endView.getUint32(end + 12, true);
  const directoryOffset = endView.getUint32(end + 16, true);
  if (count === 0xffff || directorySize === 0xffffffff || directoryOffset === 0xffffffff) {
    throw new ExcelFileError(TOO_LARGE);
  }
  if (directoryOffset + directorySize > tailStart + end) {
    throw new ExcelFileError(CANT_READ);
  }

  const directory = await sliceBytes(file, directoryOffset, directoryOffset + directorySize);
  const view = viewOf(directory);
  const decoder = new TextDecoder();
  const entries = new Map<string, ZipEntry>();
  let at = 0;
  for (let i = 0; i < count; i++) {
    if (at + DIRECTORY_BYTES > directory.length || view.getUint32(at, true) !== DIRECTORY_SIGNATURE) {
      throw new ExcelFileError(CANT_READ);
    }
    const nameLength = view.getUint16(at + 28, true);
    const next = at + DIRECTORY_BYTES + nameLength + view.getUint16(at + 30, true) + view.getUint16(at + 32, true);
    if (next > directory.length) {
      throw new ExcelFileError(CANT_READ);
    }
    // Sizes and method from here, never from the local header: Excel and .NET leave the sizes out there.
    const entry: ZipEntry = {
      name: decoder.decode(directory.subarray(at + DIRECTORY_BYTES, at + DIRECTORY_BYTES + nameLength)),
      method: view.getUint16(at + 10, true),
      compressedSize: view.getUint32(at + 20, true),
      size: view.getUint32(at + 24, true),
      headerOffset: view.getUint32(at + 42, true),
      encrypted: (view.getUint16(at + 8, true) & 1) !== 0,
    };
    if (entry.compressedSize === 0xffffffff || entry.size === 0xffffffff || entry.headerOffset === 0xffffffff) {
      throw new ExcelFileError(TOO_LARGE);
    }
    entries.set(entry.name.replace(/^\/+/, '').toLowerCase(), entry);
    at = next;
  }
  return entries;
}

// The entry's bytes as they come out of the zip, not yet counted against a limit.
async function unpacked(file: Blob, entry: ZipEntry): Promise<ReadableStream<Uint8Array>> {
  if (entry.encrypted || (entry.method !== 0 && entry.method !== 8)) {
    throw new ExcelFileError(CANT_READ);
  }
  if (entry.method === 8 && typeof DecompressionStream === 'undefined') {
    throw new ExcelFileError("This browser can't read Excel files. Update it, or save the sheet as CSV.");
  }
  const header = await sliceBytes(file, entry.headerOffset, entry.headerOffset + LOCAL_BYTES);
  if (header.length < LOCAL_BYTES || viewOf(header).getUint32(0, true) !== LOCAL_SIGNATURE) {
    throw new ExcelFileError(CANT_READ);
  }
  // The local header's name and extra field may be of other lengths than the directory's.
  const start = entry.headerOffset + LOCAL_BYTES + viewOf(header).getUint16(26, true) + viewOf(header).getUint16(28, true);
  if (start + entry.compressedSize > file.size) {
    throw new ExcelFileError(CANT_READ);
  }
  const data = file.slice(start, start + entry.compressedSize).stream();
  return entry.method === 0 ? data : data.pipeThrough(new DecompressionStream('deflate-raw'));
}

// The entry's bytes, unpacked, as a stream. Errors (as ExcelFileError) when more than maxBytes come out.
export function entryStream(file: Blob, entry: ZipEntry, maxBytes: number): ReadableStream<Uint8Array> {
  let reader: ReadableStreamDefaultReader<Uint8Array> | undefined;
  let count = 0;
  const failure = (error: unknown) => (error instanceof ExcelFileError ? error : new ExcelFileError(CANT_READ));
  return new ReadableStream<Uint8Array>({
    async start() {
      if (entry.size > maxBytes) {
        throw new ExcelFileError(TOO_LARGE);
      }
      try {
        reader = (await unpacked(file, entry)).getReader();
      } catch (e) {
        throw failure(e);
      }
    },
    async pull(controller) {
      try {
        const { done, value } = await reader!.read();
        if (done) {
          controller.close();
          return;
        }
        // Counted here too: the directory's size is only what the file says of itself.
        count += value.length;
        if (count > maxBytes) {
          void reader!.cancel().catch(() => {});
          controller.error(new ExcelFileError(TOO_LARGE));
          return;
        }
        controller.enqueue(value);
      } catch (e) {
        controller.error(failure(e));
      }
    },
    cancel(reason) {
      return reader?.cancel(reason);
    },
  });
}

// A small part as text (UTF-8, a byte order mark dropped).
export async function entryText(file: Blob, entry: ZipEntry, maxBytes: number): Promise<string> {
  const reader = entryStream(file, entry, maxBytes).getReader();
  const decoder = new TextDecoder();
  let text = '';
  for (;;) {
    const { done, value } = await reader.read();
    if (done) {
      return text + decoder.decode();
    }
    text += decoder.decode(value, { stream: true });
  }
}
