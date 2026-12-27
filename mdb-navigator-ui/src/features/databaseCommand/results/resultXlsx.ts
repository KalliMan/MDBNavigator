import { CellValue } from "../../../models/databaseCommand/result/cellValue";
import { DbTypeCategory } from "../../../models/databaseCommand/result/dbTypeCategory";
import { cellToText } from "../../../ui/dataGrid/formatCell";
import { EXCEL_MAX_CELL_CHARS, EXCEL_MAX_COLUMNS, EXCEL_MAX_ROWS } from "../../excel/excelLimits";
import { writeXlsx, XlsxCell, XlsxColumnKind } from "../../excel/xlsxWriter";
import { ExportColumn } from "./resultExport";

// The result grid's rows as an Excel workbook. A column gets Excel's numbers, dates or booleans only when every one of
// its values survives as such; otherwise the whole column is text, as the grid shows it. Half numbers and half text in
// one column would sort and filter badly in Excel, and a silently rounded bigint is worse than text.

export interface XlsxExport { blob: Blob; cutRows: number; cutColumns: number; cutValues: number }

const DECIMAL = /^-?\d+(\.\d+)?$/;
const DATE = /^\d{4}-\d{2}-\d{2}$/;
const DATE_TIME = /^(\d{4})-(\d{2})-(\d{2})(?:[ T](\d{2}):(\d{2}):(\d{2})(?:\.(\d+))?)?$/;
const EXCEL_DIGITS = 15;
const DAY_MS = 86_400_000;
const WIDTH_ROWS = 200;
const MIN_WIDTH = 8;
const MAX_WIDTH = 60;

// A double holds 15 decimal digits for certain.
function fitsNumber(value: CellValue): boolean {
  if (typeof value === 'number') {
    return Number.isFinite(value);
  }
  if (typeof value !== 'string' || !DECIMAL.test(value)) {
    return false;
  }
  const trimmed = value.includes('.') ? value.replace(/0+$/, '') : value;
  return trimmed.replace(/[-.]/g, '').replace(/^0+/, '').length <= EXCEL_DIGITS;
}

// A date or timestamp text as Excel's serial number. null when it has no exact one.
export function dateSerial(text: string): number | null {
  const match = DATE_TIME.exec(text);
  if (!match) {
    return null;
  }
  const [, year, month, day, hour = '0', minute = '0', second = '0', fraction = ''] = match;
  const y = Number(year);
  const m = Number(month);
  const d = Number(day);
  const days = Date.UTC(y, m - 1, d);
  const date = new Date(days);
  // Date.UTC carries an impossible day over into the next month; before 1900 Excel has no dates, and before 1900-03-01
  // it counts a 29 February 1900 that never was.
  if (y < 1900 || (y === 1900 && m < 3) || date.getUTCMonth() !== m - 1 || date.getUTCDate() !== d) {
    return null;
  }
  // A time is exact to the millisecond in Excel, no further.
  if (Number(hour) > 23 || Number(minute) > 59 || Number(second) > 59 || /[^0]/.test(fraction.slice(3))) {
    return null;
  }
  const milliseconds = ((Number(hour) * 60 + Number(minute)) * 60 + Number(second)) * 1000 + Number(fraction.slice(0, 3).padEnd(3, '0'));
  return (days - Date.UTC(1899, 11, 30)) / DAY_MS + milliseconds / DAY_MS;
}

// Which kind a column is written as, from every value in view. NULLs don't count.
export function columnKind(category: DbTypeCategory, values: Iterable<CellValue | undefined>): XlsxColumnKind {
  if (category !== 'Number' && category !== 'Boolean' && category !== 'DateTime') {
    return 'text';
  }
  let any = false;
  let withTime = false;
  let milliseconds = false;
  for (const value of values) {
    if (value === null || value === undefined) {
      continue;
    }
    any = true;
    if (category === 'Number') {
      if (!fitsNumber(value)) {
        return 'text';
      }
    } else if (category === 'Boolean') {
      if (typeof value !== 'boolean') {
        return 'text';
      }
    } else {
      if (typeof value !== 'string' || dateSerial(value) === null) {
        return 'text';
      }
      if (!DATE.test(value)) {
        withTime = true;
        milliseconds ||= /\.\d{0,2}[1-9]/.test(value);
      }
    }
  }
  if (!any) {
    return 'text';
  }
  if (category === 'Number') {
    return 'number';
  }
  if (category === 'Boolean') {
    return 'boolean';
  }
  if (!withTime) {
    return 'date';
  }
  return milliseconds ? 'dateTimeMs' : 'dateTime';
}

// Cut to what a cell holds, not between the two halves of a surrogate pair.
function cut(text: string): string {
  if (text.length <= EXCEL_MAX_CELL_CHARS) {
    return text;
  }
  const last = text.charCodeAt(EXCEL_MAX_CELL_CHARS - 1);
  return text.slice(0, last >= 0xd800 && last < 0xdc00 ? EXCEL_MAX_CELL_CHARS - 1 : EXCEL_MAX_CELL_CHARS);
}

// The rows in view as a workbook with one sheet, "Result".
export async function toXlsx(columns: ExportColumn[], rows: CellValue[][], view: Int32Array | null, at: Date): Promise<XlsxExport> {
  const count = view ? view.length : rows.length;
  const rowAt = (index: number) => rows[view ? view[index] : index];
  const rowCount = Math.min(count, EXCEL_MAX_ROWS - 1);
  const kept = columns.slice(0, EXCEL_MAX_COLUMNS);
  let cutValues = 0;

  function* valuesOf(column: number) {
    for (let i = 0; i < count; i++) {
      yield rowAt(i)[column];
    }
  }

  const sheetColumns = kept.map((column, c) => {
    const name = cut(column.name);
    let longest = name.length;
    // The first rows that have the column: a row that came before it did is shorter (MongoDB), and says nothing about its values.
    for (let i = 0, seen = 0; i < rowCount && seen < WIDTH_ROWS; i++) {
      const row = rowAt(i);
      if (c < row.length) {
        longest = Math.max(longest, cellToText(row[c]).length);
        seen++;
      }
    }
    return {
      name,
      kind: columnKind(column.category, valuesOf(c)),
      width: Math.min(MAX_WIDTH, Math.max(MIN_WIDTH, longest + 2)),
    };
  });

  function cellOf(value: CellValue | undefined, kind: XlsxColumnKind): XlsxCell {
    if (value === null || value === undefined) {
      return null;
    }
    switch (kind) {
      case 'number':
        return Number(value);
      case 'boolean':
        return value === true;
      case 'text': {
        const text = cellToText(value);
        const fitting = cut(text);
        if (fitting !== text) {
          cutValues++;
        }
        return fitting;
      }
      default:
        return dateSerial(value as string);
    }
  }

  // The writer asks for each row once, so every value that is cut is counted once.
  const blob = await writeXlsx({
    name: 'Result',
    columns: sheetColumns,
    rowCount,
    row: index => {
      const row = rowAt(index);
      return sheetColumns.map((column, c) => cellOf(row[c], column.kind));
    },
  }, at);

  return { blob, cutRows: count - rowCount, cutColumns: columns.length - kept.length, cutValues };
}

const formatCount = (count: number) => count.toLocaleString('en-US');

// The warning after an export that cut something, or null.
export function cutWarning({ cutRows, cutColumns, cutValues }: XlsxExport): string | null {
  const sentences: string[] = [];
  if (cutRows > 0) {
    sentences.push(`Excel holds ${formatCount(EXCEL_MAX_ROWS)} rows: the last ${formatCount(cutRows)} rows are not in the file.`);
  }
  if (cutColumns > 0) {
    sentences.push(`Excel holds ${formatCount(EXCEL_MAX_COLUMNS)} columns: the last ${formatCount(cutColumns)} are not in the file.`);
  }
  if (cutValues > 0) {
    const values = cutValues === 1 ? '1 value was' : `${formatCount(cutValues)} values were`;
    sentences.push(`${values} cut to ${formatCount(EXCEL_MAX_CELL_CHARS)} characters, the most an Excel cell holds.`);
  }
  return sentences.length > 0 ? sentences.join(' ') : null;
}
