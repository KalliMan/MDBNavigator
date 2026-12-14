import { SAMPLE_BYTES } from '../../models/csvImport/csvImportLimits';

// Index just after the last line feed (0x0A) in bytes, or -1 when there is none. A LF byte never occurs inside a
// UTF-8 character, so cutting there keeps the text valid.
export function cutAfterLastLineBreak(bytes: Uint8Array): number {
  const index = bytes.lastIndexOf(0x0A);
  return index === -1 ? -1 : index + 1;
}

export type CsvSample = { sample: Blob; isWholeFile: boolean } | { error: string };

// The start of the file for preview and script: the whole file when it fits SAMPLE_BYTES, else the first SAMPLE_BYTES
// cut after the last line break, so the server gets valid text that ends with a complete line. error: a cut file with
// no line break in its first 1 MB.
export async function readSample(file: File): Promise<CsvSample> {
  if (file.size <= SAMPLE_BYTES) {
    return { sample: file, isWholeFile: true };
  }
  const head = new Uint8Array(await file.slice(0, SAMPLE_BYTES).arrayBuffer());
  const end = cutAfterLastLineBreak(head);
  if (end === -1) {
    return { error: "The first line is longer than 1 MB, so this doesn't look like a CSV file." };
  }
  return { sample: file.slice(0, end), isWholeFile: false };
}

// "512 B", "812 KB", "12.4 MB" (1024-based, one decimal from MB up).
export function formatBytes(bytes: number): string {
  if (bytes < 1024) {
    return `${bytes} B`;
  }
  const kilobytes = bytes / 1024;
  if (Math.round(kilobytes) < 1024) {
    return `${Math.round(kilobytes)} KB`;
  }
  const megabytes = kilobytes / 1024;
  if (Number(megabytes.toFixed(1)) < 1024) {
    return `${megabytes.toFixed(1)} MB`;
  }
  return `${(megabytes / 1024).toFixed(1)} GB`;
}
