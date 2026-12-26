import { describe, expect, it } from 'vitest';
import { sheetToCsv } from './excelSheetCsv';
import { openWorkbook, type ExcelWorkbook } from './excelWorkbook';
import { BASIC, DATES_1904, TABLES } from './testing/excelFixtures';

// Workbooks that Excel itself saved (testing/make-fixtures.ps1): what it really writes, deflated parts and all.

const open = (base64: string) => openWorkbook(new Blob([Uint8Array.from(atob(base64), c => c.charCodeAt(0))]));

async function csv(workbook: ExcelWorkbook, key: string) {
  const result = await sheetToCsv(workbook, workbook.sources.find(s => s.key === key)!);
  return { ...result, text: await result.csv.text() };
}

describe('a workbook saved by Excel', () => {
  it('gives the values of every kind of cell', async () => {
    const workbook = await open(BASIC);

    expect(workbook.sources).toEqual([{ key: 'sheet:0', kind: 'sheet', name: 'Data', sheetName: 'Data', hidden: false, hasHeader: true }]);
    const result = await csv(workbook, 'sheet:0');
    expect(result.text).toBe(
      'name,quantity,price,ordered,shipped_at,at_time,active,doubled,broken,note,code,greeting\n'
      + 'Anna,1,1.1,2024-03-15,2024-03-15 13:45:30,08:15:00,true,2,,"a,b ""c""\nd",007,Здравей 🙂\n'
      + 'Boris,42,2.5,2023-12-31,2023-12-31 23:59:59,12:00:00,false,84,,plain,1e5,true\n');
    expect(result).toMatchObject({ rows: 3, columns: 12, errorCells: 1 });
  });

  it('gives the sheets, the hidden one marked, and the named table without its totals row', async () => {
    const workbook = await open(TABLES);

    expect(workbook.sheetCount).toBe(2);
    expect(workbook.sources.map(s => [s.key, s.name, s.sheetName, s.hidden])).toEqual([
      ['sheet:0', 'Orders', 'Orders', false],
      ['sheet:1', 'Old', 'Old', true],
      ['table:0', 'Sales', 'Orders', false],
    ]);
    expect(workbook.sources[2]).toMatchObject({ hasHeader: true, range: { firstRow: 3, lastRow: 6, firstColumn: 3, lastColumn: 5 } });

    expect((await csv(workbook, 'table:0')).text).toBe('id,product,amount\n1,Big apple,10.5\n2,Pear,3\n3,Plum,7.25\n');
    expect((await csv(workbook, 'sheet:1')).text).toBe('kept,value\nyes,1\n');
    // The whole sheet holds the title and the totals row too. 20.75 is the table's sum of the amounts.
    expect((await csv(workbook, 'sheet:0')).text)
      .toBe('Report,,,,\n,,id,product,amount\n,,1,Big apple,10.5\n,,2,Pear,3\n,,3,Plum,7.25\n,,Total,,20.75\n');
  });

  it('reads the dates of the 1904 date system', async () => {
    const workbook = await open(DATES_1904);

    expect(workbook.date1904).toBe(true);
    expect((await csv(workbook, 'sheet:0')).text).toBe('day,moment\n2024-03-15,1999-01-02 06:30:00\n');
  });
});
