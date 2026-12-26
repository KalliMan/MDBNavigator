import { describe, expect, it } from 'vitest';
import { sheetToCsv } from './excelSheetCsv';
import { openWorkbook } from './excelWorkbook';
import { writeXlsx, XLSX_TYPE, xmlText, type XlsxSheet } from './xlsxWriter';
import { entryText, readZipDirectory } from './zipReader';

// Built from their codes, so that no control character or lone surrogate stands in this file.
const chr = (...codes: number[]) => String.fromCharCode(...codes);
const CR = chr(13);
const LF = chr(10);
const at = new Date(2026, 11, 26, 12, 0, 0);

async function readBack(sheet: XlsxSheet) {
  const workbook = await openWorkbook(await writeXlsx(sheet, at));
  const result = await sheetToCsv(workbook, workbook.sources[0]);
  return { workbook, text: await result.csv.text() };
}

async function partText(blob: Blob, name: string) {
  return entryText(blob, (await readZipDirectory(blob)).get(name)!, 1_000_000);
}

function sheetOf(kinds: XlsxSheet['columns'][number]['kind'][], rows: ReturnType<XlsxSheet['row']>[]): XlsxSheet {
  return {
    name: 'Result',
    columns: kinds.map((kind, i) => ({ name: `c${i + 1}`, kind, width: 10 })),
    rowCount: rows.length,
    row: index => rows[index],
  };
}

describe('xmlText', () => {
  it('escapes markup and leaves quotes, tabs, line feeds and emoji as they are', () => {
    const text = `a<b>&c "d"${chr(9)}${LF} 🙂`;
    expect(xmlText(text)).toBe(`a&lt;b&gt;&amp;c "d"${chr(9)}${LF} 🙂`);
  });

  it('writes a carriage return and what XML cannot hold as _xHHHH_', () => {
    expect(xmlText(`a${CR}${LF}b`)).toBe(`a_x000D_${LF}b`);
    expect(xmlText(chr(0, 1, 0x0b, 0x1f, 0xfffe, 0xffff))).toBe('_x0000__x0001__x000B__x001F__xFFFE__xFFFF_');
  });

  it('protects a literal _xHHHH_, also one that only the next escape would complete', () => {
    expect(xmlText('_x000D_')).toBe('_x005F_x000D_');
    expect(xmlText('_x0041_x0042_')).toBe('_x005F_x0041_x005F_x0042_');
    expect(xmlText(`_x0041${CR}`)).toBe('_x005F_x0041_x000D_');
    expect(xmlText('_x41_ snake_case')).toBe('_x41_ snake_case');
  });

  it('replaces a lone surrogate, not a pair', () => {
    expect(xmlText(`a${chr(0xd800)}b${chr(0xdc00)}c${chr(0xd83d, 0xde42)}`)).toBe(`a${chr(0xfffd)}b${chr(0xfffd)}c🙂`);
  });
});

describe('writeXlsx', () => {
  it('writes exactly the six parts, typed as a workbook', async () => {
    const blob = await writeXlsx(sheetOf(['text'], [['a']]), at);
    const directory = await readZipDirectory(blob);

    expect(blob.type).toBe(XLSX_TYPE);
    expect([...directory.keys()]).toEqual([
      '[content_types].xml', '_rels/.rels', 'xl/workbook.xml', 'xl/_rels/workbook.xml.rels', 'xl/styles.xml', 'xl/worksheets/sheet1.xml',
    ]);
    for (const [name] of directory) {
      expect(await partText(blob, name)).toMatch(/^<\?xml version="1\.0" encoding="UTF-8" standalone="yes"\?>/);
    }
  });

  it('gives back text as it was, formula-like and escape-like text too', async () => {
    const values = [
      'a<b&c>"d"', `two${LF}lines`, `dos${CR}${LF}end`, ' lead ', '🙂 кирилица', '_x000D_', `bell${chr(7)}`, `_x0041${CR}`, '=1+1',
    ];
    const { workbook, text } = await readBack(sheetOf(values.map(() => 'text'), [values]));

    expect(workbook.sources).toMatchObject([{ kind: 'sheet', name: 'Result', hidden: false }]);
    const header = values.map((_, i) => `c${i + 1}`).join(',');
    const row = [
      '"a<b&c>""d"""', `"two${LF}lines"`, `"dos${CR}${LF}end"`, '" lead "', '🙂 кирилица', '_x000D_', `bell${chr(7)}`,
      `"_x0041${CR}"`, '=1+1',
    ].join(',');
    expect(text).toBe(`${header}${LF}${row}${LF}`);
  });

  it('gives back numbers, booleans, the three date kinds and nulls', async () => {
    const { text } = await readBack(sheetOf(
      ['number', 'boolean', 'date', 'dateTime', 'dateTimeMs', 'text'],
      [
        [1.5, true, 45000, 45000.5, 45000 + 45296789 / 86_400_000, null],
        [-7, false, null, null, null, 'x'],
      ]));

    expect(text).toBe('c1,c2,c3,c4,c5,c6\n'
      + '1.5,true,2023-03-15,2023-03-15 12:00:00,2023-03-15 12:34:56.789,\n'
      + '-7,false,,,,x\n');
  });

  it('writes a bold header, a frozen first row, the widths, and no element for a null', async () => {
    const sheet = sheetOf(['text', 'date'], [[null, 45000]]);
    sheet.columns[1].width = 21;
    const blob = await writeXlsx(sheet, at);
    const xml = await partText(blob, 'xl/worksheets/sheet1.xml');

    expect(xml).toContain('<pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/>');
    expect(xml).toContain('<col min="2" max="2" width="21" customWidth="1"/>');
    expect(xml).toContain('<c r="A1" s="1" t="inlineStr">');
    expect(xml).toContain('<row r="2"><c r="B2" s="2"><v>45000</v></c></row>');
    expect(xml).not.toContain('<f>');
  });

  it('keeps every row of a sheet built in several chunks, with columns beyond Z', async () => {
    const columns = 28;
    const rows = Array.from({ length: 1201 }, (_, r) => Array.from({ length: columns }, (_, c) => r * 100 + c));
    const blob = await writeXlsx(sheetOf(rows[0].map(() => 'number'), rows), at);
    const workbook = await openWorkbook(blob);
    const result = await sheetToCsv(workbook, workbook.sources[0]);

    expect(result).toMatchObject({ rows: 1202, columns });
    expect((await result.csv.text()).split('\n')[1201]).toBe(rows[1200].join(','));
    expect(await partText(blob, 'xl/worksheets/sheet1.xml')).toContain('<c r="AB1202">');
  });

  it('writes a sheet without columns', async () => {
    const xml = await partText(await writeXlsx(sheetOf([], [[]]), at), 'xl/worksheets/sheet1.xml');

    expect(xml).not.toContain('<cols>');
    expect(xml).toContain('<row r="2"></row>');
  });
});
