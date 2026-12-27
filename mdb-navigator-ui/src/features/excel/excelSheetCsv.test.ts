import { describe, expect, it } from 'vitest';
import { sheetToCsv } from './excelSheetCsv';
import { openWorkbook } from './excelWorkbook';
import { testWorkbook, type TestWorkbook } from './testing/testWorkbook';

async function convert(book: TestWorkbook, key = 'sheet:0') {
  const workbook = await openWorkbook(testWorkbook(book));
  const result = await sheetToCsv(workbook, workbook.sources.find(s => s.key === key)!);
  return { ...result, text: await result.csv.text() };
}

const sheet = (data: string, more: Partial<TestWorkbook> = {}) => convert({ sheets: [{ name: 'S', data }], ...more });

const inline = (reference: string, value: string) => `<c r="${reference}" t="inlineStr"><is><t>${value}</t></is></c>`;

describe('sheetToCsv', () => {
  it('writes shared and inline strings, rich text without its reading, and quotes what needs it', async () => {
    const result = await sheet(
      '<row r="1"><c r="A1" t="s"><v>0</v></c>'
      + '<c r="B1" t="inlineStr"><is><r><t>ri</t></r><r><t xml:space="preserve">ch </t></r><rPh><t>no</t></rPh></is></c>'
      + inline('C1', 'a,b') + inline('D1', 'say "hi"') + inline('E1', 'two_x000D_\nlines') + inline('F1', ' lead') + inline('G1', '007')
      + '<c r="H1" t="str"><f>A1&amp;"x"</f><v>формула 🙂_x005F_x000D_</v></c></row>',
      { sharedStrings: ['<t>true</t>'] });

    expect(result.text).toBe('true,"rich ","a,b","say ""hi""","two\r\nlines"," lead",007,формула 🙂_x000D_\n');
    expect(result).toMatchObject({ rows: 1, columns: 8, errorCells: 0 });
    expect(result.csv.type).toBe('text/csv');
  });

  it('writes booleans, dates by style, numbers without an exponent, and errors as empty', async () => {
    const result = await sheet(
      '<row r="1"><c r="A1" t="b"><v>1</v></c><c r="B1" t="b"><v>0</v></c><c r="C1" s="1"><v>45000</v></c>'
      + '<c r="D1" s="2"><v>45000.5</v></c><c r="E1" s="3"><v>0.75</v></c><c r="F1"><v>1.1000000000000001</v></c>'
      + '<c r="G1" s="1"><v>-3</v></c><c r="H1" t="e"><v>#DIV/0!</v></c><c r="I1" t="d"><v>2023-03-15T10:00:00</v></c>'
      + '<c r="J1" s="1" t="inlineStr"><is><t>soon</t></is></c><c r="K1"><f>1/1</f><v>1</v></c></row>',
      { cellXfs: [0, 14, 22, 20] });

    expect(result.text).toBe('true,false,2023-03-15,2023-03-15 12:00:00,18:00:00,1.1,-3,,2023-03-15T10:00:00,soon,1\n');
    expect(result.errorCells).toBe(1);
  });

  it('skips empty rows and the empty columns around the data, and fills every row to the width', async () => {
    const result = await sheet(
      '<row r="1"/><row r="2"><c r="C2" s="0"/><c r="D2"><v>1</v></c></row>'
      + '<row r="3"><c r="C3"><v></v></c><c r="D3" t="s"><v>99</v></c><c r="E3" t="e"><v>#N/A</v></c></row>'
      + '<row r="4"><c r="F4"><v>2</v></c><c r="H4" t="inlineStr"/></row>'
      + '<row r="5"><c r="A5"><v/></c></row>');

    expect(result.text).toBe('1,,\n,,2\n');
    // The error cell's row has no value, so it isn't written and its error isn't counted.
    expect(result).toMatchObject({ rows: 2, columns: 3, errorCells: 0 });
  });

  it('counts rows and cells without "r" from the previous one', async () => {
    const result = await sheet('<row><c><v>1</v></c><c><v>2</v></c></row><row><c r="B2"><v>3</v></c><c><v>4</v></c></row>');

    expect(result.text).toBe('1,2,\n,3,4\n');
  });

  it('gives no rows for an empty sheet, with or without sheetData', async () => {
    for (const data of [undefined, '']) {
      const result = await convert({ sheets: [{ name: 'S', data }] });

      expect(result).toMatchObject({ rows: 0, columns: 0, errorCells: 0 });
      expect(result.csv.size).toBe(0);
    }
  });

  it("reads a table's own range, without the totals row", async () => {
    const data = '<row r="1">' + inline('A1', 'outside') + '</row>'
      + '<row r="3">' + inline('A3', 'outside') + inline('C3', 'id') + inline('D3', 'name') + inline('E3', 'n') + '</row>'
      + '<row r="4"><c r="C4"><v>1</v></c>' + inline('F4', 'outside') + '</row>'
      + '<row r="5"/><row r="6">' + inline('C6', 'Total') + '<c r="E6"><v>9</v></c></row>';

    const withTotals = await convert({ sheets: [{ name: 'S', data, tables: ['displayName="T" ref="C3:E6" totalsRowCount="1"'] }] }, 'table:0');
    const headerless = await convert({ sheets: [{ name: 'S', data, tables: ['displayName="T" ref="C4:E5" headerRowCount="0"'] }] }, 'table:0');

    expect(withTotals.text).toBe('id,name,n\n1,,\n');
    expect(headerless.text).toBe('1,,\n');
  });

  it('refuses more than 1,600 columns', async () => {
    const wide = (last: string) => sheet(`<row r="1"><c r="A1"><v>1</v></c><c r="${last}1"><v>2</v></c></row>`);

    // BIN is column 1,600.
    expect((await wide('BIN')).columns).toBe(1600);
    await expect(wide('BIO')).rejects.toThrow("This sheet has more than 1,600 columns, the import's limit.");
    await expect(convert({ sheets: [{ name: 'S', tables: ['displayName="T" ref="A1:BIO2"'] }] }, 'table:0'))
      .rejects.toThrow('more than 1,600 columns');
    // A column far to the right is no problem on its own.
    expect((await sheet('<row r="1"><c r="XFD1"><v>1</v></c></row>')).text).toBe('1\n');
  });

  it('refuses a sheet above 100 MB as text', async () => {
    const data = '<row><c t="s"><v>0</v></c></row>'.repeat(101);

    await expect(sheet(data, { sharedStrings: [`<t>${'x'.repeat(1024 * 1024)}</t>`] }))
      .rejects.toThrow("This sheet is larger than 100 MB as text, the import's limit.");
  });

  it('reports progress, and stops on an abort', async () => {
    const workbook = await openWorkbook(testWorkbook({ sheets: [{ name: 'S', data: '<row><c><v>1</v></c></row>'.repeat(45_000) }] }));
    const seen: number[] = [];
    expect((await sheetToCsv(workbook, workbook.sources[0], { onProgress: rows => seen.push(rows) })).rows).toBe(45_000);
    expect(seen).toEqual([20_000, 40_000]);

    const controller = new AbortController();
    await expect(sheetToCsv(workbook, workbook.sources[0], { signal: controller.signal, onProgress: () => controller.abort() }))
      .rejects.toHaveProperty('name', 'AbortError');
  });
});
