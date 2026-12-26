import { describe, expect, it } from 'vitest';
import { cellPosition, openWorkbook, resolveTarget, unescapeExcelText } from './excelWorkbook';
import { STRICT, testWorkbook } from './testing/testWorkbook';
import { testZip } from './testing/testZip';

describe('unescapeExcelText', () => {
  it('turns the escapes into their characters, and keeps a protected one', () => {
    expect(unescapeExcelText('a_x000D_\nb')).toBe('a\r\nb');
    expect(unescapeExcelText('_x005F_x000D_')).toBe('_x000D_');
    expect(unescapeExcelText('_xZZZZ_ _x00_')).toBe('_xZZZZ_ _x00_');
  });
});

describe('cellPosition', () => {
  it('reads a reference', () => {
    expect(cellPosition('A')).toEqual({ column: 1, row: 0 });
    expect(cellPosition('AB').column).toBe(28);
    expect(cellPosition('B3')).toEqual({ row: 3, column: 2 });
    expect(cellPosition('XFD1048576')).toEqual({ row: 1_048_576, column: 16_384 });
  });
});

describe('resolveTarget', () => {
  it("is relative to the part's folder, or from the root", () => {
    expect(resolveTarget('', 'xl/workbook.xml')).toBe('xl/workbook.xml');
    expect(resolveTarget('xl/workbook.xml', 'worksheets/sheet1.xml')).toBe('xl/worksheets/sheet1.xml');
    expect(resolveTarget('xl/workbook.xml', '/xl/worksheets/sheet1.xml')).toBe('xl/worksheets/sheet1.xml');
    expect(resolveTarget('xl/worksheets/sheet1.xml', '../tables/./table1.xml')).toBe('xl/tables/table1.xml');
  });
});

describe('openWorkbook', () => {
  it('lists the sheets in order, then the tables in sheet order, and leaves out a chart sheet', async () => {
    const workbook = await openWorkbook(testWorkbook({
      sheets: [
        { name: 'Orders', tables: ['name="t1" displayName="Sales" ref="C3:E7" totalsRowCount="1"'] },
        { name: 'Chart', chart: true },
        { name: 'Old', state: 'veryHidden', tables: ['displayName="Bare" ref="A1" headerRowCount="0"'] },
      ],
    }));

    expect(workbook.sheetCount).toBe(2);
    expect(workbook.sources).toEqual([
      { key: 'sheet:0', kind: 'sheet', name: 'Orders', sheetName: 'Orders', hidden: false, hasHeader: true },
      { key: 'sheet:1', kind: 'sheet', name: 'Old', sheetName: 'Old', hidden: true, hasHeader: true },
      {
        key: 'table:0', kind: 'table', name: 'Sales', sheetName: 'Orders', hidden: false, hasHeader: true,
        range: { firstRow: 3, lastRow: 6, firstColumn: 3, lastColumn: 5 },
      },
      {
        key: 'table:1', kind: 'table', name: 'Bare', sheetName: 'Old', hidden: true, hasHeader: false,
        range: { firstRow: 1, lastRow: 1, firstColumn: 1, lastColumn: 1 },
      },
    ]);
    expect(workbook.partOf(workbook.sources[2]).name).toBe('xl/worksheets/sheet1.xml');
  });

  it('reads the date system, the styles and the shared strings', async () => {
    const workbook = await openWorkbook(testWorkbook({
      sheets: [{ name: 'S' }],
      date1904: true,
      cellXfs: [0, 14, 164, 165],
      numFmts: { 164: 'h:mm', 165: '0.00' },
      sharedStrings: [
        '<t xml:space="preserve"> a </t>',
        '<r><rPr><b/></rPr><t>bo</t></r><r><t>ld</t></r><rPh sb="0" eb="1"><t>reading</t></rPh>',
        '<t>line_x000D_</t>',
        '<t/>',
      ],
    }));

    expect(workbook.date1904).toBe(true);
    expect(workbook.dateKinds).toEqual([null, 'date', 'time', null]);
    expect(workbook.sharedStrings).toEqual([' a ', 'bold', 'line\r', '']);
  });

  it('reads a Strict workbook and targets from the root', async () => {
    const workbook = await openWorkbook(testWorkbook({
      sheets: [{ name: 'S', tables: ['displayName="T" ref="A1:B2"'] }], relationships: STRICT, absoluteTargets: true,
    }));

    expect(workbook.sources.map(s => s.name)).toEqual(['S', 'T']);
  });

  it('says what a file is that it can\'t read', async () => {
    const xls = new Blob([new Uint8Array([0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1])]);
    await expect(openWorkbook(xls)).rejects.toThrow('This is an old .xls workbook, or one protected with a password.');
    await expect(openWorkbook(new Blob(['a,b\n1,2\n']))).rejects.toThrow("This file can't be read as an Excel workbook (.xlsx).");
    await expect(openWorkbook(testZip({ 'a.txt': 'x' }))).rejects.toThrow("can't be read");

    const binary = testZip({
      '_rels/.rels': '<Relationships><Relationship Id="r1" Type="x/officeDocument" Target="xl/workbook.bin"/></Relationships>',
    });
    await expect(openWorkbook(binary)).rejects.toThrow('This is a binary workbook (.xlsb). Save it as .xlsx and try again.');

    await expect(openWorkbook(testWorkbook({ sheets: [{ name: 'C', chart: true }] }))).rejects.toThrow('This workbook has no sheets.');
    await expect(openWorkbook(testWorkbook({ sheets: [{ name: 'S' }], extra: { 'xl/workbook.xml': '<!DOCTYPE x><workbook/>' } })))
      .rejects.toThrow("can't be read");
    await expect(openWorkbook(testWorkbook({ sheets: [{ name: 'S', tables: ['displayName="T" ref="?"'] }] })))
      .rejects.toThrow("can't be read");
  });

  it('stops on an abort', async () => {
    const controller = new AbortController();
    controller.abort();

    await expect(openWorkbook(testWorkbook({ sheets: [{ name: 'S' }] }), controller.signal)).rejects.toHaveProperty('name', 'AbortError');
  });
});
