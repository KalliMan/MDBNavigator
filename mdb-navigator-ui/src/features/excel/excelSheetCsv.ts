import { MAX_COLUMNS, MAX_FILE_BYTES } from '../../models/csvImport/csvImportLimits';
import { serialToText } from './excelDates';
import { ExcelFileError } from './excelFileError';
import { MAX_SHEET_BYTES } from './excelLimits';
import { numberText } from './excelNumbers';
import { cellPosition, readElements, unescapeExcelText, type ExcelSource, type ExcelWorkbook } from './excelWorkbook';
import { entryStream } from './zipReader';

// One sheet or named table of a workbook as CSV, which the import then takes as any CSV file. The sheet is streamed:
// only the cells that have a value are kept.

export interface SheetCsv {
  csv: Blob;            // UTF-8, comma, RFC 4180 quoting, lines end with \n, every row the same number of fields
  rows: number;         // rows written, the header row included
  columns: number;
  errorCells: number;   // cells with an Excel error, written as empty
}

// A kept row: its cells that have a text, by their columns.
interface Row { columns: number[]; texts: string[] }

const PROGRESS_ROWS = 20_000;
const PART_CHARS = 1024 * 1024;

// The bytes the text takes as UTF-8.
function utf8Length(text: string): number {
  let length = 0;
  for (let i = 0; i < text.length; i++) {
    const code = text.charCodeAt(i);
    if (code < 0x80) {
      length += 1;
    } else if (code < 0x800) {
      length += 2;
    } else if (code >= 0xd800 && code < 0xdc00 && (text.charCodeAt(i + 1) & 0xfc00) === 0xdc00) {
      length += 4;
      i++;
    } else {
      length += 3;
    }
  }
  return length;
}

function field(text: string): string {
  if (text === '') {
    return '';
  }
  // A leading U+FEFF is quoted too: at the start of the file it would be read as a byte order mark.
  return /[",\r\n]|^ | $/.test(text) || text.charCodeAt(0) === 0xfeff ? `"${text.replace(/"/g, '""')}"` : text;
}

export async function sheetToCsv(
  workbook: ExcelWorkbook, source: ExcelSource,
  options: { signal?: AbortSignal; onProgress?: (rows: number) => void } = {},
): Promise<SheetCsv> {
  const { signal, onProgress } = options;
  const { sharedStrings, dateKinds, date1904 } = workbook;
  const range = source.range;
  const tooManyColumns = () => new ExcelFileError("This sheet has more than 1,600 columns, the import's limit.");
  if (range && range.lastColumn - range.firstColumn + 1 > MAX_COLUMNS) {
    throw tooManyColumns();
  }

  const rows: Row[] = [];
  let first = range?.firstColumn ?? Infinity;
  let last = range?.lastColumn ?? 0;
  // The fields' bytes; the commas and line ends come on top, as many as the width so far.
  let fieldBytes = 0;
  let errorCells = 0;

  let rowNumber = 0;
  let rowsRead = 0;
  let row: Row = { columns: [], texts: [] };
  let rowErrors = 0;
  let column = 0;
  let type = '';
  let style = 0;
  let value = '';
  let inline = '';

  function cellText(): string {
    switch (type) {
      case 's':
        return value === '' ? '' : sharedStrings[Number(value)] ?? '';
      case 'inlineStr':
        return unescapeExcelText(inline);
      case 'str':
        return unescapeExcelText(value);
      case 'b':
        return value === '1' ? 'true' : 'false';
      case 'e':
        rowErrors++;
        return '';
      case 'd':
        return value;
      default: {
        if (value === '') {
          return '';
        }
        const kind = dateKinds[style];
        return (kind ? serialToText(Number(value), kind, date1904) : null) ?? numberText(value);
      }
    }
  }

  function endCell() {
    if (range && (rowNumber < range.firstRow || rowNumber > range.lastRow || column < range.firstColumn || column > range.lastColumn)) {
      return;
    }
    const text = cellText();
    if (text !== '') {
      row.columns.push(column);
      row.texts.push(text);
    }
  }

  function endRow() {
    if (row.texts.length > 0) {
      // Only a row that is written counts: its errors, its columns and its size.
      rows.push(row);
      errorCells += rowErrors;
      for (let i = 0; i < row.texts.length; i++) {
        first = Math.min(first, row.columns[i]);
        last = Math.max(last, row.columns[i]);
        fieldBytes += utf8Length(field(row.texts[i]));
      }
      if (last - first + 1 > MAX_COLUMNS) {
        throw tooManyColumns();
      }
      checkSize();
    }
    rowsRead++;
    if (rowsRead % PROGRESS_ROWS === 0) {
      signal?.throwIfAborted();
      onProgress?.(rowsRead);
    }
  }

  // Early, so that a huge sheet stops before it is all in memory.
  function checkSize() {
    if (fieldBytes + rows.length * (last - first + 1) > MAX_FILE_BYTES) {
      throw new ExcelFileError("This sheet is larger than 100 MB as text, the import's limit.");
    }
  }

  signal?.throwIfAborted();
  await readElements(entryStream(workbook.file, workbook.partOf(source), MAX_SHEET_BYTES), {
    open: (name, a, parents) => {
      const parent = parents[parents.length - 1];
      if (name === 'row' && parent === 'sheetData') {
        // Without "r", a row or a cell is the one after the previous.
        rowNumber = a.r === undefined ? rowNumber + 1 : Number(a.r);
        row = { columns: [], texts: [] };
        rowErrors = 0;
        column = 0;
      } else if (name === 'c' && parent === 'row') {
        column = a.r === undefined ? column + 1 : cellPosition(a.r).column;
        type = a.t ?? 'n';
        style = Number(a.s ?? 0);
        value = '';
        inline = '';
      }
    },
    close: (name, parents) => {
      const parent = parents[parents.length - 1];
      if (name === 'c' && parent === 'row') {
        endCell();
      } else if (name === 'row' && parent === 'sheetData') {
        endRow();
      }
    },
    text: (text, parents) => {
      const parent = parents[parents.length - 1];
      if (parent === 'v' && parents[parents.length - 2] === 'c') {
        value += text;
      } else if (parent === 't' && parents.includes('is') && !parents.includes('rPh')) {
        inline += text;
      }
    },
  }, signal);

  const width = rows.length === 0 ? 0 : last - first + 1;
  const parts: string[] = [];
  let part = '';
  const fields = new Array<string>(width);
  for (const written of rows) {
    fields.fill('');
    for (let i = 0; i < written.texts.length; i++) {
      fields[written.columns[i] - first] = field(written.texts[i]);
    }
    part += `${fields.join(',')}\n`;
    if (part.length >= PART_CHARS) {
      parts.push(part);
      part = '';
    }
  }
  parts.push(part);

  return { csv: new Blob(parts, { type: 'text/csv' }), rows: rows.length, columns: width, errorCells };
}
