import { describe, expect, it } from 'vitest';
import { CellValue } from '../../../models/databaseCommand/result/cellValue';
import { DbTypeCategory } from '../../../models/databaseCommand/result/dbTypeCategory';
import { sheetToCsv } from '../../excel/excelSheetCsv';
import { openWorkbook } from '../../excel/excelWorkbook';
import { entryText, readZipDirectory } from '../../excel/zipReader';
import { ExportColumn } from './resultExport';
import { columnKind, cutWarning, dateSerial, toXlsx, XlsxExport } from './resultXlsx';

const at = new Date(2026, 11, 26, 12, 0, 0);
const column = (name: string, category: DbTypeCategory): ExportColumn => ({ name, category });

async function readBack(result: XlsxExport) {
  const workbook = await openWorkbook(result.blob);
  return (await (await sheetToCsv(workbook, workbook.sources[0])).csv.text());
}

async function sheetXml(result: XlsxExport) {
  const entry = (await readZipDirectory(result.blob)).get('xl/worksheets/sheet1.xml')!;
  return entryText(result.blob, entry, 10_000_000);
}

describe('columnKind', () => {
  it('writes numbers only when Excel holds every digit of every value', () => {
    expect(columnKind('Number', [1, -2.5, null, undefined, '123456789012345', '-0.000123456789012345', '1.50000000000000000000']))
      .toBe('number');
    expect(columnKind('Number', [0.1 + 0.2])).toBe('number');
    for (const value of ['1234567890123456', '9223372036854775807', '1000000000000000000', '1.234567890123456', 'NaN', 'Infinity', '1e5', '']) {
      expect(columnKind('Number', [1, value])).toBe('text');
    }
    expect(columnKind('Number', [NaN])).toBe('text');
    expect(columnKind('Number', [Infinity])).toBe('text');
  });

  it('writes booleans only when every value is one', () => {
    expect(columnKind('Boolean', [true, null, false])).toBe('boolean');
    expect(columnKind('Boolean', [true, 1])).toBe('text');
  });

  it('tells dates, timestamps and timestamps with milliseconds apart', () => {
    expect(columnKind('DateTime', ['2024-01-31', null])).toBe('date');
    expect(columnKind('DateTime', ['2024-01-31', '2024-01-31 10:20:30'])).toBe('dateTime');
    expect(columnKind('DateTime', ['2024-01-31T10:20:30.000000'])).toBe('dateTime');
    expect(columnKind('DateTime', ['2024-01-31 10:20:30', '2024-01-31 10:20:30.120'])).toBe('dateTimeMs');
  });

  it('keeps a column as text when one value has no exact Excel date', () => {
    for (const value of ['2024-01-31 10:20:30+02', '10:20:30', 'infinity', '1900-02-28', '2024-02-30', '2024-01-31 10:20:30.1234']) {
      expect(columnKind('DateTime', ['2024-01-31', value])).toBe('text');
    }
  });

  it('writes every other category, and a column of NULLs, as text', () => {
    expect(columnKind('Text', ['1', '2'])).toBe('text');
    expect(columnKind('Other', [1])).toBe('text');
    expect(columnKind('Number', [null, null])).toBe('text');
    expect(columnKind('DateTime', [])).toBe('text');
  });
});

describe('dateSerial', () => {
  it('gives the days since 1899-12-30 and the time as a fraction', () => {
    expect(dateSerial('2023-03-15')).toBe(45000);
    expect(dateSerial('2023-03-15 12:00:00')).toBe(45000.5);
    expect(dateSerial('1900-03-01')).toBe(61);
    expect(dateSerial('9999-12-31')).toBe(2958465);
    expect(dateSerial('2023-03-15T00:00:00.5')).toBe(45000 + 500 / 86_400_000);
  });

  it('is null for what Excel has no date for', () => {
    for (const value of ['1900-02-28', '1899-12-31', '0050-01-01', '2024-02-30', '2024-13-01', '2024-01-01 24:00:00',
      '2024-01-01 10:60:00', '2024-01-01 10:00:60', '2024-01-01 10:00:00.0001', 'today']) {
      expect(dateSerial(value)).toBeNull();
    }
  });
});

describe('cutWarning', () => {
  const result = (cutRows: number, cutColumns: number, cutValues: number) =>
    ({ blob: new Blob(), cutRows, cutColumns, cutValues });

  it('is null when nothing was cut', () => {
    expect(cutWarning(result(0, 0, 0))).toBeNull();
  });

  it('says what was cut', () => {
    expect(cutWarning(result(1500, 0, 1))).toBe(
      'Excel holds 1,048,576 rows: the last 1,500 rows are not in the file. 1 value was cut to 32,767 characters, the most an Excel cell holds.');
    expect(cutWarning(result(0, 2, 3000))).toBe(
      'Excel holds 16,384 columns: the last 2 are not in the file. 3,000 values were cut to 32,767 characters, the most an Excel cell holds.');
  });
});

describe('toXlsx', () => {
  it('writes each column as its kind', async () => {
    const columns = [
      column('id', 'Number'), column('big', 'Number'), column('ok', 'Boolean'), column('day', 'DateTime'),
      column('at', 'DateTime'), column('note', 'Text'), column('tags', 'Other'),
    ];
    const rows: CellValue[][] = [
      [1, '1234567890123456789', true, '2023-03-15', '2023-03-15 12:00:00', '=1+1', ['a', 'b']],
      [2, '5', null, null, null, null, null],
    ];
    const result = await toXlsx(columns, rows, null, at);
    const xml = await sheetXml(result);

    expect(await readBack(result)).toBe('id,big,ok,day,at,note,tags\n'
      + '1,1234567890123456789,true,2023-03-15,2023-03-15 12:00:00,=1+1,"[""a"",""b""]"\n'
      + '2,5,,,,,\n');
    expect(xml).toContain('<c r="A2"><v>1</v></c>');
    // A bigint of 19 digits keeps the whole column as text.
    expect(xml).toContain('<c r="B3" t="inlineStr">');
    expect(xml).toContain('<c r="D2" s="2"><v>45000</v></c>');
    expect(xml).toContain('<c r="E2" s="3"><v>45000.5</v></c>');
    expect(xml).not.toContain('<f>');
    expect(result).toMatchObject({ cutRows: 0, cutColumns: 0, cutValues: 0 });
  });

  it('writes the rows of a filtered and sorted view, and decides the kind from them alone', async () => {
    const rows: CellValue[][] = [['10'], ['99999999999999999999'], ['30']];
    const result = await toXlsx([column('n', 'Number')], rows, Int32Array.of(2, 0), at);

    expect(await readBack(result)).toBe('n\n30\n10\n');
    expect(await sheetXml(result)).toContain('<c r="A2"><v>30</v></c>');
  });

  it('cuts a value and a column name to what a cell holds, and counts the values', async () => {
    const long = 'x'.repeat(32_766) + '🙂tail';
    const result = await toXlsx([column('n'.repeat(40_000), 'Text'), column('t', 'Text')], [[long, 'y'.repeat(32_767)]], null, at);
    const [header, values] = (await readBack(result)).split('\n');

    expect(header).toBe(`${'n'.repeat(32_767)},t`);
    // The emoji would be cut in half at 32,767, so it goes whole.
    expect(values).toBe(`${'x'.repeat(32_766)},${'y'.repeat(32_767)}`);
    expect(result.cutValues).toBe(1);
  });

  it('leaves out the columns beyond the last one Excel has', async () => {
    const columns = Array.from({ length: 16_386 }, (_, i) => column(`c${i}`, 'Number'));
    const result = await toXlsx(columns, [columns.map((_, i) => i)], null, at);

    expect(result.cutColumns).toBe(2);
    expect(await sheetXml(result)).toContain('<c r="XFD2"><v>16383</v></c></row>');
  });

  it('sets the widths from the header and the first rows, between 8 and 60', async () => {
    const result = await toXlsx([column('a', 'Text'), column('b', 'Text'), column('a long header', 'Text')],
      [['1', 'z'.repeat(100), '']], null, at);
    const xml = await sheetXml(result);

    expect(xml).toContain('<col min="1" max="1" width="8" customWidth="1"/>');
    expect(xml).toContain('<col min="2" max="2" width="60" customWidth="1"/>');
    expect(xml).toContain('<col min="3" max="3" width="15" customWidth="1"/>');
  });

  it('measures a column that came late from its own rows, also when they are sorted', async () => {
    const rows = [...Array.from({ length: 300 }, () => ['1']), ['1', 'x'.repeat(36)]];
    const columns = [column('a', 'Text'), column('late', 'Text')];
    const reversed = Int32Array.from(rows, (_, i) => rows.length - 1 - i);

    for (const view of [null, reversed]) {
      expect(await sheetXml(await toXlsx(columns, rows, view, at))).toContain('<col min="2" max="2" width="38" customWidth="1"/>');
    }
  });
});
